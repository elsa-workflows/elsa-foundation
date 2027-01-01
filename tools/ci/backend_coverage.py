#!/usr/bin/env python3
"""Compare tracked backend inputs or inspect a complete revision. A clean diff is not a full review."""
import argparse
import hashlib
import json
import posixpath
import re
import subprocess
import sys
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path, PurePosixPath
from xml.etree import ElementTree

import affected_tests
import local_tests
import module_layout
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


def project_xml(project: str, text: str) -> ElementTree.Element:
    try:
        return ElementTree.fromstring(text)
    except ElementTree.ParseError as error:
        raise ValueError(f"Cannot read {project}: {error}") from error


def executable_test(root: ElementTree.Element) -> bool:
    # TestTierCheck uses the Test SDK. Folders also contain helper libraries and mock providers.
    return (any(node.get("Include") == "Microsoft.NET.Test.Sdk" for node in root.findall(".//{*}PackageReference"))
            or any((node.text or "").strip().lower() == "true" for node in root.findall(".//{*}IsTestProject")))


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
            if not isinstance(manifest, dict) or not text(manifest.get("identity")):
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
    other_suites: list[str]
    wire_models: set[str]
    findings: list[dict]


def workspace_packages(tree: affected_tests.Tree) -> dict[str, dict]:
    # The local runner skips unreadable manifests. A coverage report must account for every input.
    paths = [path for path in tree.files if path.endswith("/package.json") and "/node_modules/" not in path]
    manifests = {}
    for path, contents in tree.read_many(paths).items():
        try:
            package = json.loads(contents)
        except ValueError as error:
            raise ValueError(f"Invalid {path}: {error}") from error
        if not isinstance(package, dict) or "name" in package and not text(package["name"]):
            raise ValueError(f"Invalid package in {path}")
        for key in ("scripts", "dependencies", "devDependencies", "peerDependencies", "optionalDependencies"):
            entries = package.get(key, {})
            if not isinstance(entries, dict) or not all(isinstance(value, str) for value in entries.values()):
                raise ValueError(f"Invalid {key} in {path}")
        manifests[posixpath.dirname(path)] = package

    packages = local_tests.studio_packages(tree)
    # A partial workspace parse can still find ui while losing every client under modules/.
    clients = {path for path in manifests if path != "studio" and "studio" in PurePosixPath(path).parts}
    omitted = clients - packages.keys()
    if not packages or omitted:
        raise ValueError(f"Incomplete {local_tests.STUDIO_WORKSPACE}. Missing Studio packages: {sorted(omitted)}")
    names = set()
    for path, package in packages.items():
        name = package["name"]
        if name in names:
            raise ValueError(f"Duplicate workspace name {name} in {path}")
        names.add(name)
        optional = manifests[path].get("optionalDependencies", {})
        package["uses"].update(key for key, version in optional.items() if version.startswith("workspace:"))
    for path, package in packages.items():
        if unresolved := package["uses"] - names:
            raise ValueError(f"Unknown workspace dependencies in {path}: {sorted(unresolved)}")
    return packages


def tracked_inputs(commit: str) -> dict[str, dict]:
    files = {}
    for entry in new_mess.git("ls-tree", "-r", "-z", commit).decode().split("\0")[:-1]:
        details, path = entry.split("\t", 1)
        mode, object_type, blob = details.split()
        if object_type != "blob":
            raise ValueError(f"Cannot inventory {object_type} at {path}")
        files[path] = dict(mode=mode, blob=blob, kind=kind(path))
    return files


def backend_test_input(path: str) -> bool:
    # The inventory also covers test trees outside the module layout check.
    return path.startswith(("tests/", "hosts/tests/")) or module_layout.is_backend_test(path)


def snapshot(commit: str) -> Snapshot:
    # Every tracked blob is a subject. Neither the server solution nor the test matrix sets the scope.
    files = tracked_inputs(commit)
    tree = affected_tests.Tree.revision(commit)
    if tree.file_set != set(files):
        raise ValueError(f"Partial inventory at {commit}: {sorted(tree.file_set ^ set(files))}")
    missing = ROOTS - tree.dirs
    if missing:
        raise ValueError(f"Missing roots at {commit}: {', '.join(sorted(missing))}")
    graph = affected_tests.build_graph(tree)
    server = solution(tree, affected_tests.SOLUTION)
    studio = solution(tree, STUDIO)
    # The shared dependency graph understands C# projects only. Never label other real projects as missing.
    candidates = {path for path in files if re.search(r"\.\w+proj$", path, re.IGNORECASE)}
    unsupported = (candidates | ((server | studio) & tree.file_set)) - graph.projects
    if unsupported:
        raise ValueError(f"Unsupported projects at {commit}: {', '.join(sorted(unsupported))}")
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
    linked = defaultdict(set)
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
        xml = project_xml(project, texts[project])
        if backend_test_input(project):
            for source, _ in module_layout.explicit_test_links(PurePosixPath(project).parent, xml):
                if backend_test_input(source):
                    linked[source].add(project)
        info["test"] = executable_test(xml)
        if info["solution"] not in {"studio", "template"} and info["test"] and project not in tiers:
            record(project, "missing-tier", [test_tiers.MANIFEST])
        if project in tiers and not info["test"]:
            record(project, "obsolete-tier", [test_tiers.MANIFEST])

    for path, info in files.items():
        info["projects"] = sorted(graph.owners(path) or linked.get(path, ()))
        if path in linked and (additional := linked[path].difference(info["projects"])):
            info["linkedConsumers"] = sorted(additional)
    packages = workspace_packages(tree)
    return Snapshot(commit, graph, files, projects, packages, other_test_suites(tree, packages),
                    module_wire_models(tree), findings)


def contract_names(signature: str):
    # Use the same generic identities as module_layout.declarations, e.g. Result<,>.
    arguments = []
    for token in re.findall(r"\b[A-Z]\w*(?:\.\w+)*(?:\s*<)?|[<>,]", signature):
        if token.endswith("<"):
            arguments.append(token[:-1].rstrip() + "<")
        elif token == ",":
            if arguments:
                arguments[-1] += ","
        elif token == ">":
            if arguments:
                yield arguments.pop() + ">"
        else:
            yield token


def contract_references(signature: str, scopes: set[str], aliases: dict[str, str]):
    # In "string Message" and "Result[] Items", only the type can lead to another model.
    signature = re.sub(r"(?<=[\w\]?>])\s+@?\w+(?=\s*[,)=;{])", " ", signature)
    if aliases:
        signature = new_mess.WORD.sub(lambda match: aliases.get(match[0], match[0]), signature)
    for token in contract_names(signature):
        prefix, _, name = token.rpartition(".")
        if prefix:
            yield prefix, name
        for scope in scopes:
            yield (scope + "." + prefix if prefix else scope), name


def module_wire_models(tree: affected_tests.Tree) -> set[str]:
    # API contracts can live beside their operation or in Core. A context in the API assembly
    # can register a model such as SecretMetadata whose name alone says nothing about its callers.
    paths = [path for path in tree.files if re.match(r"^(?:(?:modules|foundation)/[^/]+|engine)/src/.*\.cs$", path)]
    declarations = defaultdict(list)
    pending = set()
    for path, source in tree.read_many(paths).items():
        module = path.split("/src/", 1)[0]
        source = new_mess.COMMENT_OR_LITERAL.sub(new_mess.blank, source)
        namespaces = {match[1] for match in module_layout.NAMESPACE.finditer(source)}
        aliases = dict(re.findall(r"\busing\s+(\w+)\s*=\s*([^;{}]+);", source))
        scopes = (namespaces or {module}) | set(module_layout.USING.findall(source))
        for namespace in namespaces:
            while "." in namespace:
                namespace = namespace.rpartition(".")[0]
                scopes.add(namespace)
        containers = []

        def visible_at(position):
            return scopes | {name for start, end, name in containers if start <= position < end}

        # An endpoint and its models can share a file. Follow the selected declaration only.
        for symbol, match in zip(module_layout.declarations(source), module_layout.TYPE.finditer(source), strict=True):
            parent, _, name = symbol.name.replace("@", "").rpartition(".")
            end = match.end()
            if match["kind"] != "enum" and source[end:end + 1] == "{":
                end = new_mess.block_end(source, end)
                containers.append((match.start(), end, (symbol.namespace or module) + "." + symbol.name))
            entry = path, match, end, visible_at(match.start()), aliases
            for scope in {symbol.namespace or module, module}:
                owner = scope + "." + parent if parent else scope
                declarations[owner, name].append(entry)
        # A query bound by the endpoint need never pass through a JSON serializer.
        for pattern in (r"\bJsonSerializable(?:Attribute)?\s*\(\s*typeof\s*\(([^)]+)\)",
                        r"\b(?:Api)?Endpoint(?:WithoutRequest|WithResult)?\s*<([^;{}]+)>"):
            for binding in re.finditer(pattern, source):
                pending.update(contract_references(binding[1], visible_at(binding.start()) | {module}, aliases))

    # Follow each declaration once, even through cycles, partial types and multiple imports.
    selected = set()
    visited = set()
    while pending:
        for path, match, end, scopes, aliases in declarations.pop(pending.pop(), ()):
            if match in visited:
                continue
            visited.add(match)
            selected.add(path)
            pending.update(contract_references(match.string[match.start("rest"):end], scopes, aliases))
    return selected


def other_test_suites(tree: affected_tests.Tree, packages: dict) -> list[str]:
    # Workspace discovery already includes its own spec files. Independent runners report by script.
    workspaces = {path for path, package in packages.items() if package["test"]}
    suites = workspaces.copy()
    scripts = []
    for path in tree.files:
        name = posixpath.basename(path)
        if path.startswith(".github/workflows/") and path.endswith((".yml", ".yaml")):
            scripts.append(path)
        elif re.search(r"\.[cm]?[jt]sx?$", name):
            if any(path.startswith(package + "/") for package in workspaces):
                continue
            if re.search(r"(?:^test[-_]|\.(?:test|spec)\.)", name):
                suites.add(path)
            else:
                scripts.append(path)
        elif (re.fullmatch(r"(?:test_.*|.*_tests?|tests)\.py", name)
              or re.fullmatch(r"(?:Test-.*|.*\.Tests)\.ps1", name, re.I)
              or re.fullmatch(r"(?:test[-_].*|.*[-_]test)\.sh", name)):
            suites.add(path)
        elif name.endswith(".py"):
            scripts.append(path)

    # CI also runs tests inside otherwise ordinary commands, including the map generator.
    for path, source in tree.read_many(scripts).items():
        if path.startswith(".github/workflows/"):
            for target in re.findall(r"dotnet run --project (\S+)[^\n]*?\bself-test\b", source):
                owners = [p for p in tree.files if p.endswith(".csproj") and (p == target or posixpath.dirname(p) == target)]
                if len(owners) != 1:
                    raise ValueError(f"{path}: cannot resolve self-test project {target}")
                suites.add(owners[0])
        elif path.endswith(".py"):
            if re.search(r"^def self_test\(", source, re.MULTILINE):
                suites.add(path)
        elif re.search(r"""['"]node:test['"]""", source):
            suites.add(path)
    return sorted(suites)


def rule_set() -> str:
    digest = hashlib.sha256()
    for name in ("backend_coverage", "module_layout", "affected_tests", "change_scope", "new_mess",
                 "local_tests", "test_results", "test_tiers"):
        digest.update(Path(__file__).with_name(name + ".py").read_text(encoding="utf-8").encode())
    return digest.hexdigest()


def inventory(head: str, base: str | None = None) -> dict:
    previous = snapshot(revision(base)) if base is not None else None
    current = snapshot(revision(head))
    selected = current.graph.projects
    findings = current.findings
    studio_tests = sorted(name for name, package in current.packages.items() if package["test"])
    if previous:
        # A project move can change who builds a file without changing its blob.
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
                ruleSet=rule_set(), changed=changed if previous else None,
                previousProjects=previous.projects if previous else None,
                wireModels=sorted(current.wire_models | previous.wire_models if previous else current.wire_models),
                otherTestSuites=current.other_suites,
                previousOtherTestSuites=previous.other_suites if previous else None,
                studio=dict(packages=packages, affectedTests=studio_tests),
                head=current.commit, files=current.files, projects=current.projects, selected=sorted(selected),
                findings=sorted(findings, key=lambda row: (row["path"], row["rule"])))


# The layout check supplies structured findings. The other suites run in a build or a clean
# installation. Their producer records what ran and where to inspect it, including stored-data CI.
RISK_CHECKS = ("hosts", "execution", "performance", "providers", "generated-clients", "studio-journeys")
CHECKS = ("semantic", "core-dependencies", "installed-consumer", "protected-operations", "stored-contracts",
          "dependencies") + RISK_CHECKS


def same_revision(report: dict, result: dict) -> bool:
    return isinstance(result, dict) and all(key in result and result[key] == report[key]
                                            for key in ("mode", "base", "head"))


def text(value) -> bool:
    return isinstance(value, str) and bool(value.strip())


def add_findings(report: dict, result: dict, name: str, incomplete: list[str]):
    items = result.get("findings")
    if not isinstance(items, list):
        incomplete.append(f"{name}: missing or invalid findings")
        return
    for item in items:
        if (not isinstance(item, dict)
                or not all(text(item.get(key)) for key in ("path", "rule", "subject", "observed", "advice"))
                or item["path"] not in report["files"] or "owner" not in item
                or item["owner"] is not None and not text(item["owner"])):
            incomplete.append(f"{name}: invalid finding or path outside the inventory")
            return
        report["findings"].append({key: item[key] for key in ("path", "rule", "subject", "observed", "advice", "owner")})


def reviewed(item: dict) -> bool:
    return all(text(item.get(key)) for key in ("reason", "reviewer", "proof"))


def api_input(path: str, parts: set[str]) -> bool:
    if parts & {"tests", "e2e-tests"}:
        return False
    return (bool(parts & {"Api", "Clients", "Endpoints"})
            or path.endswith(("Endpoint.cs", "Api.cs", "ApiRequest.cs", "ApiResponse.cs", "JsonContext.cs"))
            or any(part.endswith((".Api", ".Client")) for part in parts))


def evidence_subjects(report: dict) -> dict[str, list[str]]:
    # These are minimum subjects, derived independently of the submitted receipts. A shared
    # run can cover several paths. Naming one provider does not cover a second provider.
    required = {name: set() for name in RISK_CHECKS}
    required["dependencies"] = set(report.get("selected", []))
    required["studio-journeys"].update(report["studio"]["affectedTests"])
    wire_models = set(report.get("wireModels", []))
    paths = report["files"] if report["mode"] == "full" else report["changed"]
    for path in paths:
        if path.lower().endswith((".md", ".mdx", ".rst")):
            continue  # Keep the document in the inventory without treating it as executable code.
        parts = set(PurePosixPath(path).parts)
        if "studio" in parts:
            required["studio-journeys"].add(path)
        if (path.startswith(("hosts/", "studio/src/apps/", "engine/src/Hosting/"))
                or any(part.endswith((".Host", ".Hosting")) for part in parts)):
            required["hosts"].add(path)
        if path in wire_models or api_input(path, parts):
            required["generated-clients"].add(path)
            # Studio can consume the API through its shared SDK without a module-local client.
            required["studio-journeys"].add(path)
        if parts & {"Persistence", "Migrations", "EntityFrameworkCore"} or re.search(
                r"Sqlite|PostgreSQL|Npgsql|MySql|SqlServer|EntityFrameworkCore", path, re.I):
            required["providers"].add(path)
        if path.startswith(("engine/", "foundation/Actors/")):
            required["execution"].add(path)
            required["performance"].add(path)
    return {name: sorted(values) for name, values in required.items()}


def producer_results(report: dict, layout: dict, evidence: dict) -> list[str]:
    incomplete = []
    if isinstance(layout, dict) and text(layout.get("error")):
        incomplete.append(f"layout: {layout['error']}")
    elif not same_revision(report, layout):
        incomplete.append("layout: missing, invalid or stale result")
    else:
        report["protected"] = layout.get("protected", [])
        report["baseProtected"] = layout.get("baseProtected", [])
        add_findings(report, layout, "layout", incomplete)

    valid = (same_revision(report, evidence) and evidence.get("ruleSet") == report["ruleSet"]
             and isinstance(evidence.get("checks"), dict))
    checks = evidence["checks"] if valid else {}
    report["checks"] = {}
    report["requiredSubjects"] = evidence_subjects(report)
    for name in CHECKS:
        check = checks.get(name)
        if (not isinstance(check, dict) or check.get("head") != report["head"]
                or any(key in check and check[key] != report[key] for key in ("base", "mode", "ruleSet"))):
            incomplete.append(f"{name}: missing or stale result")
            continue
        report["checks"][name] = check
        required = report["requiredSubjects"].get(name, [])
        if check.get("status") == "inapplicable":
            if (report["mode"] == "full" or name not in RISK_CHECKS or required
                    or not reviewed(check) or check.get("findings")):
                incomplete.append(f"{name}: required or without a reviewed reason")
        elif check.get("status") != "passed":
            incomplete.append(f"{name}: {check.get('status', 'unknown outcome')}")
        elif type(check.get("examined")) is not int or check["examined"] <= 0 or not text(check.get("proof")):
            incomplete.append(f"{name}: empty selection or missing proof")
        elif required:
            sources = check.get("subjects", [])
            if not names(sources, empty=True):
                incomplete.append(f"{name}: invalid list of covered subjects")
            elif missing := set(required) - set(sources):
                incomplete.append(f"{name}: no evidence for {', '.join(sorted(missing))}")
        if "findings" in check:
            add_findings(report, check, name, incomplete)
    return incomplete


def review_findings(report: dict, evidence: dict) -> list[str]:
    # No receipt may mark a still-reproducing finding fixed. A fix is verified by rerunning its rule.
    reviews = evidence.get("reviews", {}) if same_revision(report, evidence) else {}
    problems, seen = [], set()
    if not isinstance(reviews, dict):
        problems.append("Invalid finding reviews")
        reviews = {}
    for finding in report["findings"]:
        path = finding["path"]
        subject = [report["ruleSet"], path, report["files"].get(path, {}).get("blob"),
                   finding["owner"], finding["rule"], finding.get("subject"), finding.get("observed"),
                   finding.get("evidence")]
        key = hashlib.sha256(json.dumps(subject, sort_keys=True).encode()).hexdigest()
        finding.update(id=key, disposition="open")
        finding.pop("review", None)
        seen.add(key)
        if key not in reviews:
            continue
        review = reviews[key]
        if (not isinstance(review, dict) or review.get("status") != "justified" or not text(finding["owner"])
                or review.get("head") != report["head"] or not reviewed(review)):
            problems.append(f"{path}: stale, ownerless or unsupported justification for {finding['rule']}")
            continue
        finding.update(disposition="justified", review=review)
    for key in sorted(reviews.keys() - seen):
        problems.append(f"Stale review for an absent or changed observation: {key}")
    return problems


def names(value, *, empty=False) -> bool:
    return (isinstance(value, list) and (empty or bool(value))
            and all(text(name) and name != "*" for name in value) and len(value) == len(set(value)))


def project_history(report: dict, changes: dict) -> dict[str, list[str]]:
    before, after = report["previousProjects"], report["projects"]
    if not isinstance(changes, dict) or changes.keys() - before.keys():
        raise ValueError("Project changes must name a project in the previous inventory")
    successors = {}
    predecessors = {path: [] for path in after}
    for path in sorted(before):
        if path not in changes:
            if path not in after:
                raise ValueError(f"{path}: missing move or retirement evidence")
            targets = [path]
        else:
            change = changes[path]
            if not isinstance(change, dict) or not text(change.get("proof")) or not names(change.get("to"), empty=True):
                raise ValueError(f"{path}: invalid project mapping or missing proof")
            targets = sorted(change["to"])
            if not targets and not text(change.get("reason")):
                raise ValueError(f"{path}: missing retirement reason")
            if path in after and path not in targets:
                raise ValueError(f"{path}: cannot retire a project still in the tree")
        successors[path] = targets
        for target in targets:
            if target not in after:
                raise ValueError(f"{path}: missing successor {target}")
            predecessors[target].append(path)

    for path, sources in predecessors.items():
        after[path]["predecessors"] = sources
    report["addedProjects"] = sorted(path for path, sources in predecessors.items() if not sources)
    report["retiredProjects"] = sorted(path for path, targets in successors.items() if not targets)
    report["projectChanges"] = changes
    return successors


@dataclass
class Case:
    project: str
    name: str
    skipped: bool
    observations: set[tuple[str, str, str]]


def test_inventory(projects: dict, other_suites: list[str], suites: dict, commit: str) -> dict[str, Case]:
    # Preserve the individual display names and parameters. CI's method-level retry list folds theory cases.
    expected = {path for path, info in projects.items() if info["test"] and info.get("solution") != "template"}
    expected.update(other_suites)
    if not expected:
        raise ValueError(f"No test suites discovered at {commit}")
    if not isinstance(suites, dict) or expected != suites.keys():
        missing = expected ^ suites.keys() if isinstance(suites, dict) else expected
        raise ValueError(f"{commit}: inconsistent test inventory for {sorted(missing)}")
    cases = {}
    for project, suite in sorted(suites.items()):
        if (not isinstance(suite, dict) or suite.get("status") != "passed"
                or not text(suite.get("proof")) or not names(suite.get("cases"))
                or type(suite.get("count")) is not int or len(suite["cases"]) != suite["count"]
                or not names(suite.get("skipped", []), empty=True) or not isinstance(suite.get("observations", []), list)):
            raise ValueError(f"{project}: invalid or incomplete test discovery at {commit}")
        skipped = set(suite.get("skipped", []))
        if len(skipped) == len(suite["cases"]):
            raise ValueError(f"{project}: all cases skipped at {commit}")
        if not skipped.issubset(suite["cases"]):
            raise ValueError(f"{project}: skipped case missing from discovery at {commit}")
        for name in suite["cases"]:
            cases[f"{project}::{name}"] = Case(project, name, name in skipped, set())
        for item in suite.get("observations", []):
            if (not isinstance(item, dict) or not names(item.get("cases"))
                    or not all(text(item.get(key)) for key in ("risk", "input", "assertion"))):
                raise ValueError(f"{project}: invalid test observation at {commit}")
            for name in item["cases"]:
                key = f"{project}::{name}"
                if key not in cases:
                    raise ValueError(f"{key}: no such case at {commit}")
                cases[key].observations.add((item["risk"], item["input"], item["assertion"]))
    return cases


def removed_cases(before: dict[str, Case], after: dict[str, Case], successors: dict, moves: dict,
                  retirements: list) -> set[str]:
    if not isinstance(moves, dict) or moves.keys() - before.keys():
        raise ValueError("A test move must name an original test")
    lost, claims = set(), {}
    for identity, case in sorted(before.items()):
        targets = successors.get(case.project, [case.project])
        candidates = [f"{project}::{case.name}" for project in targets]
        if identity in moves:
            move = moves[identity]
            if (not isinstance(move, dict) or not text(move.get("proof")) or not text(move.get("to"))
                    or move["to"] not in after
                    or case.project in successors and after[move["to"]].project not in targets):
                raise ValueError(f"{identity}: invalid move, missing target or missing proof")
            candidates = [move["to"]]
        matches = [key for key in candidates if key in after and (case.skipped or not after[key].skipped)
                   and case.observations <= after[key].observations]
        if not matches:
            if identity in moves:
                raise ValueError(f"{identity}: move loses test coverage")
            lost.add(identity)
        elif len(matches) > 1:
            raise ValueError(f"{identity}: ambiguous test move, identify the surviving case")
        else:
            claims.setdefault(matches[0], set()).add(identity)

    # A consolidation may leave exactly one case with the old name. Only a documented removal
    # can disambiguate its other predecessors. Validate the actual evidence below.
    retired = {identity for group in retirements if isinstance(group, dict) and names(group.get("removed"))
               for identity in group["removed"]}
    for target, sources in claims.items():
        if len(sources) > 1:
            if len(sources - retired) != 1 or sources & retired & moves.keys():
                raise ValueError(f"{target}: ambiguous test move from {sorted(sources)}")
            lost.update(sources & retired)
    return lost


def retirement_gaps(groups: list, removed: set[str], before: dict, after: dict, proofs: list) -> list[str]:
    gaps, accounted = [], set()
    for group in groups:
        if (not isinstance(group, dict) or not text(group.get("behavior")) or not text(group.get("proof"))
                or not names(group.get("removed"))):
            gaps.append("A retirement needs a behavior, explicit case names and proof")
            continue
        behavior = group["behavior"]
        cases = set(group["removed"])
        unexpected = cases - (removed - accounted)
        if unexpected:
            gaps.append(f"{behavior}: repeated or unremoved cases {sorted(unexpected)}")
            continue
        accounted.update(cases)
        for key in sorted(cases):
            if not before[key].observations:
                gaps.append(f"{key}: missing original risk, input and assertion")
        if "decision" in group:
            if not text(group["decision"]) or "survivors" in group:
                gaps.append(f"{behavior}: provide either surviving cases or an explicit retirement decision")
                continue
        elif not names(group.get("survivors")):
            gaps.append(f"{behavior}: missing surviving proof or retirement decision")
            continue
        covered = {}
        for key in sorted(group.get("survivors", [])):
            if key not in after or after[key].skipped:
                gaps.append(f"{behavior}: missing or skipped survivor {key}")
            else:
                for observation in after[key].observations:
                    covered.setdefault(observation, []).append(key)
        for key in sorted(cases):
            for observation in sorted(before[key].observations):
                risk, value, assertion = observation
                record = dict(case=key, behavior=behavior, proof=group["proof"], risk=risk, input=value, assertion=assertion)
                if "decision" in group:
                    proofs.append(record | {"decision": group["decision"]})
                elif observation in covered:
                    proofs.append(record | {"survivors": covered[observation]})
                else:
                    gaps.append(f"{key}: no surviving proof for {risk}, {value}, {assertion}")
    return gaps + [f"{key}: uncovered removal" for key in sorted(removed - accounted)]


def reconcile(report: dict, evidence: dict) -> list[str]:
    if not same_revision(report, evidence) or not isinstance(evidence.get("tests"), dict):
        return ["Missing or stale test inventories for this comparison"]
    try:
        successors = project_history(report, evidence.get("projectChanges", {}))
        base, head = report["base"], report["head"]
        before = test_inventory(report["previousProjects"], report.get("previousOtherTestSuites", []),
                                evidence["tests"].get(base), base)
        after = test_inventory(report["projects"], report.get("otherTestSuites", []), evidence["tests"].get(head), head)
        report["testMoves"] = evidence.get("testMoves", {})
        groups = evidence.get("retirements", [])
        if not isinstance(groups, list):
            raise ValueError("Expected a list of retirement records")
        removed = removed_cases(before, after, successors, report["testMoves"], groups)
        report["removedTests"] = sorted(removed)
        report["testProof"] = {commit: {path: suite["proof"] for path, suite in evidence["tests"][commit].items()}
                               for commit in (base, head)}
        report["retainedTestCount"] = len(before) - len(removed)
        report["removalProof"] = []
        return retirement_gaps(groups, removed, before, after, report["removalProof"])
    except ValueError as error:
        return [str(error)]


def run_layout(report: dict, options: argparse.Namespace) -> dict:
    try:
        return module_layout.review(report["head"], report["base"], protected_results=options.protected_results,
                                    base_protected_results=options.base_protected_results)
    except (ValueError, OSError, ElementTree.ParseError, subprocess.CalledProcessError) as error:
        return {"error": str(error)}


def main(args=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--full", action="count", help="Review the entire head without diff selection.")
    mode.add_argument("--base", action="append", help="Report new findings compared with this revision.")
    parser.add_argument("--head", action="append", required=True, help="Commit to review, independent of the working directory.")
    parser.add_argument("--evidence", action="append", type=Path, help="Revision-specific results from the other checks.")
    module_layout.add_protected_arguments(parser)
    parser.add_argument("--json", action="store_true", help="Include every tracked input and project.")
    options = parser.parse_args(args)
    if (options.full or 0) > 1 or any(len(values or []) > 1 for values in (options.base, options.head, options.evidence)):
        parser.error("Specify each mode, revision and evidence path only once")
    base = options.base[0] if options.base else None
    head = options.head[0]
    report = {"mode": "full" if options.full else "change", "base": base, "head": head}
    try:
        report = inventory(head, base)
        evidence = json.loads(options.evidence[0].read_text(encoding="utf-8")) if options.evidence else {}
        report["incomplete"] = producer_results(report, run_layout(report, options), evidence)
        report["incomplete"].extend(review_findings(report, evidence))
        report["findings"].sort(key=lambda row: (row["path"], row["rule"], row["id"]))
        report["open"] = sum(row["disposition"] == "open" for row in report["findings"])
        if report["mode"] == "change":
            report["incomplete"].extend(reconcile(report, evidence))
        elif same_revision(report, evidence) and isinstance(evidence.get("tests"), dict):
            cases = test_inventory(report["projects"], report["otherTestSuites"], evidence["tests"].get(report["head"]),
                                   report["head"])
            report["discoveredTests"] = len(cases)
        else:
            report["incomplete"].append("Missing or stale full test inventory")
    except (ValueError, OSError, subprocess.CalledProcessError, test_tiers.ManifestError) as error:
        report.setdefault("incomplete", []).append(str(error))

    outcome = 2 if report["incomplete"] else 1 if report["open"] else 0
    report["scope"] = "Verification evidence only. Secrets acceptance, backend sign-off and release authorization are separate."
    report["outcome"] = ("clean", "open", "incomplete")[outcome]
    if options.json:
        print(json.dumps(report, indent=2, sort_keys=True))
    else:
        print(f"{report['mode']} {report.get('base') or ''} {report['head']} — {report['outcome']}")
        if "projects" in report:
            print(f"{len(report['files'])} files, {len(report['projects'])} projects, "
                  f"{len(report['selected'])} selected, {len(report['findings'])} findings. Use --json for all inputs.")
        print(report["scope"])
        for problem in report["incomplete"]:
            print(f"Incomplete: {problem}")
        for item in report.get("findings", []):
            evidence = item.get("observed") or ", ".join(item["evidence"])
            print(f"{item['path']} [{item['rule']}, {item.get('disposition', 'open')}] "
                  f"{item.get('owner') or 'unresolved'}: {evidence}")
    return outcome


if __name__ == "__main__":
    sys.exit(main())
