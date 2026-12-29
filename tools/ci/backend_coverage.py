#!/usr/bin/env python3
"""Compare tracked backend inputs or inspect a complete revision. A clean diff is not a full review."""
import argparse
import json
import posixpath
import re
import subprocess
import sys
from dataclasses import dataclass
from pathlib import Path, PurePosixPath
from xml.etree import ElementTree

import affected_tests
import local_tests
import new_mess
import test_tiers


ROOTS = {"engine", "foundation", "modules", "hosts", "tests", "tools", "samples", "studio", "e2e-tests"}
STUDIO = "studio/Elsa.Studio.slnx"


def revision(ref: str) -> str:
    if not ref.strip():
        raise ValueError("An empty revision is not a baseline")
    result = subprocess.run(["git", "rev-parse", "--verify", "--end-of-options", ref + "^{commit}"],
                            capture_output=True, text=True)
    if result.returncode:
        raise ValueError(f"Cannot read revision {ref!r}")
    return result.stdout.strip()


def solution(tree: affected_tests.Tree, name: str) -> set[str]:
    try:
        root = ElementTree.fromstring(tree.read(name))
    except ElementTree.ParseError as error:
        raise ValueError(f"Cannot read {name}: {error}") from error
    paths = [entry.get("Path") for entry in root.iter("Project")]
    if root.tag != "Solution" or not paths or not all(paths):
        raise ValueError(f"{name} has no usable project list")
    return {posixpath.normpath(posixpath.join(posixpath.dirname(name), path.replace("\\", "/"))) for path in paths}


def executable_test(project: str, text: str) -> bool:
    # TestTierCheck uses the Test SDK. Folders also contain helper libraries and mock providers.
    try:
        root = ElementTree.fromstring(text)
    except ElementTree.ParseError as error:
        raise ValueError(f"Cannot read {project}: {error}") from error
    return (any(node.get("Include") == "Microsoft.NET.Test.Sdk" for node in root.iter("PackageReference"))
            or any((node.text or "").strip().lower() == "true" for node in root.iter("IsTestProject")))


def kind(path: str) -> str:
    parts = PurePosixPath(path).parts
    if path.endswith(".csproj"):
        return "project"
    if "Migrations" in parts and re.fullmatch(r"(\d{14}_.*|.*ModelSnapshot)\.cs", parts[-1]):
        return "migration"
    if path.endswith((".g.cs", ".generated.cs", ".Designer.cs")) or "Generated" in parts:
        return "generated"
    if "Fixtures" in parts or "fixtures" in parts:
        return "fixture"
    if "tests" in parts or parts[0] == "e2e-tests":
        return "test"
    if "studio" in parts:
        return "studio"
    if path.endswith((".props", ".targets", ".proj", ".slnx", ".slnf")) or "/" not in path and path.endswith(".json"):
        return "build"
    if parts[0] == "tools":
        return "tool"
    if parts[0] == "samples":
        return "sample"
    if path.endswith((".cs", ".fs", ".vb", ".razor", ".ps1", ".py", ".sh", ".ts", ".tsx", ".js", ".proto", ".sql")):
        return "source"
    return "supporting input"


def template_manifest(tree: affected_tests.Tree, project: str) -> str | None:
    for folder in PurePosixPath(project).parents:
        marker = str(folder / ".template.config/template.json")
        if marker in tree.file_set:
            manifest = json.loads(tree.read(marker))
            if not isinstance(manifest, dict) or not manifest.get("identity"):
                raise ValueError(f"Invalid template identity in {marker}")
            return marker
    return None


@dataclass
class Snapshot:
    commit: str
    graph: affected_tests.Graph
    files: dict[str, dict]
    projects: dict[str, dict]
    packages: dict[str, dict]
    findings: list[dict]


def snapshot(commit: str) -> Snapshot:
    # Every tracked blob is a subject. Neither the server solution nor the test matrix sets the scope.
    blobs = new_mess.blobs(commit)
    tree = affected_tests.Tree.revision(commit)
    if tree.file_set != set(blobs):
        raise ValueError(f"Partial inventory at {commit}: {sorted(tree.file_set ^ set(blobs))}")
    missing = ROOTS - tree.dirs
    if missing:
        raise ValueError(f"Missing roots at {commit}: {', '.join(sorted(missing))}")
    graph = affected_tests.build_graph(tree)
    server = solution(tree, affected_tests.SOLUTION)
    studio = solution(tree, STUDIO)
    manifest = test_tiers.load(tree.read(test_tiers.MANIFEST))
    tiers = {}
    if not isinstance(manifest["projects"], list):
        raise ValueError(f"{test_tiers.MANIFEST} has no test tier list")
    for entry in manifest["projects"]:
        if not isinstance(entry, dict) or not text(entry.get("project")):
            raise ValueError(f"Invalid test tier entry in {test_tiers.MANIFEST}")
        project, tier = entry["project"], entry.get("tier")
        if project in tiers or tier not in ("pr", "integration"):
            raise ValueError(f"Invalid or duplicate test tier for {project}")
        tiers[project] = tier

    findings = []
    projects = {}

    def record(path, rule, evidence):
        findings.append(dict(path=path, rule=rule, owner=posixpath.dirname(path), evidence=evidence))

    for path in sorted((server | studio | set(tiers)) - graph.projects):
        record(path, "missing-project", [name for name, members in (
            (affected_tests.SOLUTION, server), (STUDIO, studio), (test_tiers.MANIFEST, tiers)) if path in members])
    texts = tree.read_many(sorted(graph.projects))
    for project in sorted(graph.projects):
        info = projects[project] = {"solution": None, "tier": tiers.get(project)}
        if project in server:
            info.update(solution="server", evidence=affected_tests.SOLUTION)
        elif project in studio and "studio" in PurePosixPath(project).parts:
            info.update(solution="studio", evidence=STUDIO)
        elif marker := template_manifest(tree, project):
            info.update(solution="template", evidence=marker)
        else:
            record(project, "outside-solution", [affected_tests.SOLUTION, STUDIO])
        info["test"] = executable_test(project, texts[project])
        if info["solution"] not in {"studio", "template"} and info["test"] and project not in tiers:
            record(project, "missing-tier", [test_tiers.MANIFEST])
        if project in tiers and not info["test"]:
            record(project, "obsolete-tier", [test_tiers.MANIFEST])

    files = {}
    for path, (blob, _) in sorted(blobs.items()):
        owners = graph.owners(path)
        # Keep shared inputs even when no C# project owns them. Do not silently drop a new root.
        files[path] = dict(blob=blob, kind=kind(path), projects=sorted(owners))
    return Snapshot(commit, graph, files, projects, local_tests.studio_packages(tree), findings)


def inventory(head: str, base: str | None = None) -> dict:
    previous = snapshot(revision(base)) if base is not None else None
    current = snapshot(revision(head))
    selected = current.graph.projects
    findings = current.findings
    studio_tests = sorted(name for name, package in current.packages.items() if package["test"])
    if previous:
        changed = sorted(path for path in previous.files.keys() | current.files.keys()
                         if previous.files.get(path) != current.files.get(path))
        studio_tests, _ = local_tests.studio_selection(changed, current.packages)
        if changed:
            decision = affected_tests.decide(changed, current.graph)
            if not decision.everything:
                selected = decision.affected
        else:
            selected = set()
        findings = [item for item in findings if item not in previous.findings]
    packages = {name: package | {"uses": sorted(package["uses"])} for name, package in current.packages.items()}
    return dict(mode="change" if previous else "full", base=previous.commit if previous else None,
                studio=dict(packages=packages, affectedTests=studio_tests),
                head=current.commit, files=current.files, projects=current.projects, selected=sorted(selected),
                findings=sorted(findings, key=lambda row: (row["path"], row["rule"])))


# The layout check supplies structured findings. The other suites run in a build or a clean
# installation. Their producer records what ran and where to inspect it, including stored-data CI.
CHECKS = ("semantic", "core-dependencies", "installed-consumer", "protected-operations", "stored-contracts")


def same_revision(report: dict, result: dict) -> bool:
    return isinstance(result, dict) and all(key in result and result[key] == report[key]
                                            for key in ("mode", "base", "head"))


def text(value) -> bool:
    return isinstance(value, str) and bool(value.strip())


def producer_results(report: dict, layout: dict, evidence: dict) -> list[str]:
    incomplete = []
    if not same_revision(report, layout) or not isinstance(layout.get("findings"), list):
        incomplete.append("layout: missing, invalid or stale result")
    else:
        for item in layout["findings"]:
            if (not isinstance(item, dict)
                    or not all(text(item.get(key)) for key in ("path", "rule", "subject", "observed", "advice"))
                    or item["path"] not in report["files"] or "owner" not in item
                    or item["owner"] is not None and not text(item["owner"])):
                incomplete.append("layout: invalid finding or path outside the inventory")
                break
            report["findings"].append(item)

    valid = same_revision(report, evidence) and isinstance(evidence.get("checks"), dict)
    checks = evidence["checks"] if valid else {}
    report["checks"] = {}
    for name in CHECKS:
        check = checks.get(name)
        if not isinstance(check, dict):
            incomplete.append(f"{name}: missing or stale result")
            continue
        report["checks"][name] = check
        if check.get("status") != "passed":
            incomplete.append(f"{name}: {check.get('status', 'unknown outcome')}")
        elif type(check.get("examined")) is not int or check["examined"] <= 0 or not text(check.get("proof")):
            incomplete.append(f"{name}: empty selection or missing proof")
    return incomplete


def run_layout(report: dict) -> dict:
    command = [sys.executable, str(Path(__file__).with_name("module_layout.py")), "--json", "--head", report["head"]]
    command.extend(["--base", report["base"]] if report["base"] else ["--full"])
    result = subprocess.run(command, capture_output=True, text=True)
    if result.returncode not in (0, 1):
        return {}
    try:
        layout = json.loads(result.stdout)
    except json.JSONDecodeError:
        return {}
    # Do not let a failed check report a clean result via an empty object or a truncated stream.
    if not isinstance(layout, dict) or bool(layout.get("findings")) != bool(result.returncode):
        return {}
    return layout


def main(args=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--full", action="store_true", help="Review the entire head without diff selection.")
    mode.add_argument("--base", help="Report new findings compared with this revision.")
    parser.add_argument("--head", required=True, help="Commit to review, independent of the working directory.")
    parser.add_argument("--evidence", type=Path, help="Revision-specific results from the other checks.")
    parser.add_argument("--json", action="store_true", help="Include every tracked input and project.")
    options = parser.parse_args(args)
    report = {"mode": "full" if options.full else "change", "base": options.base, "head": options.head}
    try:
        report = inventory(options.head, options.base)
        evidence = json.loads(options.evidence.read_text(encoding="utf-8")) if options.evidence else {}
        report["incomplete"] = producer_results(report, run_layout(report), evidence)
        report["findings"].sort(key=lambda row: (row["path"], row["rule"], row.get("subject", "")))
    except (ValueError, OSError, subprocess.CalledProcessError, test_tiers.ManifestError) as error:
        report["incomplete"] = [str(error)]

    outcome = 2 if report["incomplete"] else 1 if report["findings"] else 0
    report["outcome"] = ("clean", "open", "incomplete")[outcome]
    if options.json:
        print(json.dumps(report, indent=2, sort_keys=True))
    else:
        print(f"{report['mode']} {report.get('base') or ''} {report['head']} — {report['outcome']}")
        if "projects" in report:
            print(f"{len(report['files'])} files, {len(report['projects'])} projects, "
                  f"{len(report['selected'])} selected, {len(report['findings'])} findings. Use --json for all inputs.")
        for problem in report["incomplete"]:
            print(f"Incomplete: {problem}")
        for item in report.get("findings", []):
            evidence = item.get("observed") or ", ".join(item["evidence"])
            print(f"{item['path']} [{item['rule']}] {item.get('owner') or 'unresolved'}: {evidence}")
    return outcome


if __name__ == "__main__":
    sys.exit(main())
