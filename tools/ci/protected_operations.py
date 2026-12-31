#!/usr/bin/env python3
"""Run the protected service tests on a clean checkout and publish only complete observations."""

import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from xml.etree import ElementTree

from local_tests import BUILD_TIMEOUT_SECONDS, DEFAULT_PROJECT_MINUTES, HANG_TIMEOUT, Slot
from module_layout import protected_operations
from test_results import NS


# Enrol a service independently of the tests that exercise it. Each test run also lists
# the methods of the compiled contract, independently of the data rows in its theories.
CONTRACTS = {
    ("modules/Decisions/src/Design/Elsa.Decisions.Design.csproj", "Elsa.Decisions.Design.IDecisionAdministration"):
        "modules/Decisions/tests/Design/Tests/Elsa.Decisions.Design.Tests.csproj",
    ("modules/Secrets/src/Core/Elsa.Secrets.Core.csproj", "Elsa.Secrets.Core.Management.ISecretAdministration"):
        "modules/Secrets/tests/Tests/Elsa.Secrets.Tests.csproj",
}
INVENTORY = "Elsa.ProtectedContract "


def execution_sources(run: ElementTree.ElementTree, results: list[ElementTree.Element]) -> dict[str, Path]:
    """Bind each result to the assembly VSTest ran, independently of the test's own output."""
    definitions = {}
    for test in run.findall("t:TestDefinitions/t:UnitTest", NS):
        method = test.find("t:TestMethod", NS)
        execution = test.find("t:Execution", NS)
        if method is None or not method.get("codeBase") or execution is None or test.get("id") in definitions:
            raise ValueError("Expected distinct test definitions with their source assemblies")
        definitions[test.get("id")] = execution.get("id"), Path(method.get("codeBase")).resolve()

    sources = {}
    for result in results:
        execution, source = definitions.get(result.get("testId"), (None, None))
        if not execution or execution != result.get("executionId"):
            raise ValueError("Each test result must match its own execution and source assembly")
        sources[execution] = source
    return sources


def verify(path: Path, head: str, assemblies: dict[tuple[str, str], Path],
           baselines: Path = Path("eng/public-api")) -> int:
    observed = protected_operations(str(path), head)
    contracts = set()
    expected = set()
    executions = [execution for row in observed for execution in row["executions"]]
    if len(executions) != len(set(executions)):
        raise ValueError("One test execution cannot prove more than one operation")

    run = ElementTree.parse(path)
    results = run.findall("t:Results/t:UnitTestResult", NS)
    for key in ("testId", "executionId"):
        identities = {result.get(key) for result in results}
        if not all(identities) or len(identities) != len(results):
            raise ValueError(f"Every protected case must have a distinct {key}")
    sources = execution_sources(run, results)
    for result in results:
        for line in result.findtext("t:Output/t:StdOut", "", NS).splitlines():
            if not line.strip().startswith(INVENTORY):
                continue
            row = json.loads(line.strip().removeprefix(INVENTORY))
            if not isinstance(row, dict) or row.get("head") != head:
                raise ValueError("Expected the compiled contract inventory for the tested revision")
            key = row.get("project"), row.get("contract")
            if not all(isinstance(item, str) for item in key) or key not in assemblies or key in contracts:
                raise ValueError("Unexpected or duplicate compiled contract")
            if result.get("executionId") in executions:
                raise ValueError("The compiled contract inventory needs its own test")
            if sources[result.get("executionId")] != assemblies[key]:
                raise ValueError(f"Wrong test assembly for the inventory of {key}")
            contracts.add(key)
            methods = row.get("operations")
            if (not isinstance(methods, list) or not methods
                    or not all(isinstance(name, str) and name.strip() for name in methods)
                    or len(set(methods)) != len(methods)):
                raise ValueError("Each operation needs a distinct, nonempty name")
            attempts = row.get("attempts")
            if (not isinstance(attempts, list) or not all(name in methods for name in attempts)
                    or len(set(attempts)) != len(attempts)):
                raise ValueError("Expected the compiled list of operations with Try")
            folder = baselines / Path(key[0]).stem
            shipped = set((folder / "PublicAPI.Shipped.txt").read_text().splitlines())
            changes = set((folder / "PublicAPI.Unshipped.txt").read_text().splitlines())
            removed = {line.removeprefix("*REMOVED*") for line in changes if line.startswith("*REMOVED*")}
            verify_views(key[1], methods, attempts, (shipped | changes) - removed)
            expected.update((*key, method) for method in methods)

    if contracts != assemblies.keys():
        raise ValueError(f"Missing compiled contracts: {sorted(assemblies.keys() - contracts)}")
    actual = {(row["project"], row["contract"], row["operation"]) for row in observed}
    if expected != actual:
        raise ValueError(f"Missing operations: {sorted(expected - actual)}. Unexpected operations: {sorted(actual - expected)}")
    for row in observed:
        key = row["project"], row["contract"]
        if any(sources[execution] != assemblies[key] for execution in row["executions"]):
            raise ValueError(f"Wrong test assembly for {key} {row['operation']}")
    return len(actual)


def verify_views(contract: str, methods: list[str], attempts: list[str], lines: set[str]) -> None:
    """PublicApiAnalyzers does not report missing entries from generated source."""
    task = "System.Threading.Tasks.Task"
    auth = "Elsa.Foundation.Identity.Core.Authorization."
    expected = {contract + "Permissions", f"{contract}.Can.get -> {contract}Permissions!"}
    if attempts:
        expected.update({contract + "Attempts", f"{contract}.Try.get -> {contract}Attempts!"})
    for method in methods:
        declarations = [line for line in lines if line.startswith(f"{contract}.{method}(")]
        if len(declarations) != 1:
            raise ValueError(f"Expected one API declaration for {contract}.{method}")
        signature, result = declarations[0].removeprefix(contract).rsplit(" -> ", 1)
        expected.add(f"{contract}Permissions{signature} -> {task}<bool>!")
        if method in attempts:
            if result == task + "!":
                value = auth + "OperationAuthorization"
            elif result.startswith(task + "<") and result.endswith(">!"):
                payload = result.removeprefix(task + "<").removesuffix(">!")
                value = f"{auth}AuthorizationAttempt<{payload}>!"
            else:
                raise ValueError(f"Unsupported return type for {method}")
            expected.add(f"{contract}Attempts{signature} -> {task}<{value}>!")
    actual = {line for line in lines if line.startswith(tuple(contract + suffix for suffix in
              ("Permissions.", "Attempts.", ".Can.get ", ".Try.get "))) or line in {contract + "Permissions", contract + "Attempts"}}
    if actual != expected:
        raise ValueError(f"Generated API mismatch. Missing {sorted(expected - actual)}. Unexpected {sorted(actual - expected)}")


def checkout(head: str) -> None:
    def git(*args):
        return subprocess.check_output(["git", *args], text=True).strip()

    if git("rev-parse", "HEAD") != head:
        raise ValueError("The checkout is not the requested commit")
    if git("status", "--porcelain", "--untracked-files=normal"):
        raise ValueError("The checkout must be clean")


def build_assemblies(head: str, directory: Path) -> dict[str, Path]:
    """Use MSBuild's actual output paths, including any project-specific overrides."""
    targets = {}
    for project in sorted(set(CONTRACTS.values())):
        checkout(head)
        output = directory / f"target-{len(targets)}.txt"
        subprocess.run(["dotnet", "build", project, "-c", "Release", "-p:RestoreLockedMode=true",
                        "-t:Rebuild", "-getProperty:TargetPath", f"-getResultOutputFile:{output}",
                        "--nologo", "-v:q"], check=True, timeout=BUILD_TIMEOUT_SECONDS)
        target = Path(output.read_text(encoding="utf-8-sig").strip()).resolve()
        if not target.is_file() or target in targets.values():
            raise ValueError(f"Expected a distinct test assembly for {project}")
        targets[project] = target
    return targets


def run(head: str, output: Path) -> int:
    if output.exists() or output.is_symlink():
        raise ValueError("Use a new output path for each run")
    checkout(head)
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as results:
        report = Path(results) / "operations.trx"
        with Slot("build", 1, worktree=os.getcwd()):
            targets = build_assemblies(head, Path(results))
        # One VSTest invocation keeps the complete run and its execution IDs in a single TRX.
        with Slot("test", 1, worktree=os.getcwd()):
            checkout(head)
            subprocess.run(["dotnet", "vstest", *targets.values(), "--TestCaseFilter:Category=ProtectedOperation",
                            f"--ResultsDirectory:{results}", f"--Blame:CollectHangDump;TestTimeout={HANG_TIMEOUT}",
                            f"--Logger:trx;LogFileName={report.name}"],
                           env={**os.environ, "ELSA_TEST_REVISION": head}, check=True, timeout=DEFAULT_PROJECT_MINUTES * 60)
        checkout(head)
        count = verify(report, head, {key: targets[project] for key, project in CONTRACTS.items()})
        os.link(report, output)  # Publish only a complete file. Never replace another run.
        return count


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--head", required=True, help="Full SHA of the candidate or its base, as checked out.")
    parser.add_argument("--output", type=Path, required=True, help="New TRX path outside the source tree.")
    args = parser.parse_args()
    try:
        count = run(args.head, args.output.absolute())
        print(f"Verified {count} protected operations at {args.head}. Wrote {args.output}.")
    except (OSError, ValueError, ElementTree.ParseError, subprocess.SubprocessError) as error:
        print(f"Protected operation check incomplete: {error}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main())
