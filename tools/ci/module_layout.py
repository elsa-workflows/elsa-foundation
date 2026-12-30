#!/usr/bin/env python3
"""Check ADR 0103 per declaration, in a change or across a complete revision."""

from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from collections.abc import Iterator
from dataclasses import asdict, dataclass
import json
from operator import attrgetter
from pathlib import PurePosixPath
import posixpath
import re
import subprocess
import sys
from xml.etree import ElementTree

from new_mess import COMMENT_OR_LITERAL, blank, blobs, block_end, git, is_production, moves, read_blobs
from test_results import NS

TYPE_FOLDERS = {"Models", "Services", "Contracts", "Helpers", "Extensions", "Requests", "Responses",
                "Endpoints", "Controllers", "Handlers", "Validators"}
NAMESPACE = re.compile(r"\bnamespace\s+([\w.]+)\s*([;{])", re.MULTILINE)
USING = re.compile(r"^using\s+(?:static\s+)?([\w.]+);", re.MULTILINE)

TYPE = re.compile(
    r"(?:^|(?<=[;{}\]]))[ \t]*"
    r"(?P<modifiers>(?:(?:public|internal|file|private|protected|sealed|abstract|static|partial|readonly|ref|unsafe|new)\s+)*)"
    r"(?P<kind>interface|class|enum|record(?:\s+(?:class|struct))?|struct|delegate\s+[^;{}]+?)\s+"
    r"(?P<name>@?\w+)(?:\s*<(?P<parameters>[^;{}()<>]+)>)?(?=\s*(?:[(:;{]|where\b))(?P<rest>[^;{]*)", re.MULTILINE)
CONSTRAINTS = re.compile(r"\bwhere\s.*", re.DOTALL)
NESTED = re.compile(r"\([^()]*\)|<[^<>]*>")


def is_backend_test(path: str) -> bool:
    return re.match(r"^(?:engine|(?:foundation|modules)/[^/]+)/tests/", path) is not None


def logical_path(item: ElementTree.Element, include: str) -> str | None:
    for key in ("Link", "LinkBase"):
        metadata = item.findall("{*}" + key)
        if metadata and (key in item.attrib or len(metadata) != 1 or "Condition" in metadata[0].attrib):
            return None
        value = item.get(key, metadata[0].text if metadata else None)
        if value:
            path = value.replace("\\", "/")
            return path if key == "Link" else posixpath.join(path, posixpath.basename(include))
    return posixpath.basename(include)


def explicit_test_links(folder: PurePosixPath, xml: ElementTree.Element) -> Iterator[tuple[str, str]]:
    """Only unconditional, literal Compile items can prove ownership without evaluating MSBuild."""
    indirect = re.compile(r"[*?$%@;:]")
    overrides = set()
    for item in xml.findall(".//{*}ItemGroup/{*}Compile"):
        target = item.get("Remove") or item.get("Update")
        if target:
            if indirect.search(target):
                return  # The effective Compile list requires MSBuild evaluation.
            overrides.add(posixpath.normpath(target.replace("\\", "/")))
    for group in xml.findall("./{*}ItemGroup"):
        if "Condition" in group.attrib:
            continue
        for item in group.findall("{*}Compile"):
            if "Condition" in item.attrib or "Exclude" in item.attrib:
                continue
            include = item.get("Include", "").replace("\\", "/")
            if (not include.endswith(".cs") or include.startswith("/") or indirect.search(include)
                    or posixpath.normpath(include) in overrides):
                continue
            link = logical_path(item, include)
            if not link or link.startswith("/") or indirect.search(link) or ".." in PurePosixPath(link).parts:
                continue
            yield posixpath.normpath(str(folder / include)), posixpath.normpath(link)


@dataclass(frozen=True)
class Project:
    path: PurePosixPath
    root: str
    links: tuple[tuple[str, str], ...]

    @classmethod
    def parse(cls, path: str, text: str) -> Project:
        try:
            xml = ElementTree.fromstring(text)
        except ElementTree.ParseError as error:
            raise ValueError(f"{path}: {error}") from error
        roots = {node.text.strip() for node in xml.iter() if node.tag.rsplit("}", 1)[-1] == "RootNamespace" and node.text}
        if len(roots) > 1 or any("$" in root for root in roots):
            raise ValueError(f"{path}: cannot determine a single RootNamespace")
        project = PurePosixPath(path)
        links = tuple(explicit_test_links(project.parent, xml)) if is_backend_test(path) else ()
        return cls(project, next(iter(roots), project.stem), links)

    def namespace(self, folder: PurePosixPath) -> str:
        return ".".join([self.root, *folder.relative_to(self.path.parent).parts])


@dataclass(frozen=True)
class Finding:
    path: str
    rule: str
    owner: str | None
    subject: str
    observed: str
    advice: str

    @property
    def identity(self) -> tuple[str, str, str]:
        # A move can change the owning assembly without changing what is wrong.
        return self.rule, "" if self.rule == "sibling-import" else self.subject, self.observed


def is_backend_file(path: str) -> bool:
    if not path.endswith(".cs") or path.endswith((".Designer.cs", ".g.cs")):
        return False
    parts = PurePosixPath(path).parts
    root = 1 if parts[0] == "engine" else 2
    if parts[0] not in {"engine", "foundation", "modules"} or len(parts) <= root or parts[root] not in {"src", "tests"}:
        return False
    # Migrations tests and the workflow Templates capability are ordinary source.
    return not ("Migrations" in parts and re.match(r"\d{14}_|.*ModelSnapshot\.cs$", parts[-1]))


@dataclass(frozen=True)
class Declaration:
    namespace: str
    name: str
    contract: str | None = None
    file_local: bool = False


def declarations(source: str) -> Iterator[Declaration]:
    """Qualify nested declarations with their containing types, including generic arity."""
    scopes = [(match.end(), block_end(source, match.end() - 1) if match[2] == "{" else len(source), match[1])
              for match in NAMESPACE.finditer(source)]
    containers = []
    for match in TYPE.finditer(source):
        namespace = ".".join(name for start, end, name in scopes if start <= match.start("kind") < end)
        while containers and containers[-1][0] <= match.start("kind"):
            containers.pop()
        parameters = match["parameters"]
        arity = "<" + "," * parameters.count(",") + ">" if parameters else ""
        identifier = match["name"].removeprefix("@")
        name = identifier + arity
        qualified = ".".join([parent for _, parent, _ in containers] + [name])
        modifiers = match["modifiers"].split()
        file_local = "file" in modifiers or any(local for _, _, local in containers)
        exposed = {"public", "internal"}.intersection(modifiers)
        contract = match["kind"] == "interface" and exposed and re.match(r"I[A-Z]", name)
        yield Declaration(namespace, qualified, identifier if contract else None, file_local)
        if source[match.end():match.end() + 1] == "{":
            containers.append((block_end(source, match.end()), name, file_local))


@dataclass(frozen=True)
class ProtectedContract:
    """A tested registration is valid only for its exact project and sources."""
    project: str
    namespace: str
    name: str
    inputs: frozenset[tuple[str, str]]


def protected_operations(path: str, head: str) -> list[dict]:
    """Read observations emitted after the application tests have asserted the effects of each call."""
    run = ElementTree.parse(path).getroot()
    summary = run.find("t:ResultSummary", NS)
    counters = run.find("t:ResultSummary/t:Counters", NS)
    results = run.findall("t:Results/t:UnitTestResult", NS)
    if (summary is None or summary.get("outcome") != "Completed" or counters is None
            or counters.get("total") != str(len(results)) or counters.get("passed") != str(len(results))
            or any(counters.get(key, "0") != "0" for key in ("failed", "error", "aborted", "timeout", "notExecuted"))
            or any(info.get("outcome") == "Error" for info in run.iterfind(".//t:RunInfo", NS))
            or any(result.get("outcome") != "Passed" for result in results)):
        raise ValueError("Protected operation results require a complete passing TRX run")

    observations = defaultdict(dict)
    marker = "Elsa.ProtectedOperation "
    for result in results:
        for line in result.findtext("t:Output/t:StdOut", "", NS).splitlines():
            if not line.strip().startswith(marker):
                continue
            record = json.loads(line.strip().removeprefix(marker))
            if (not isinstance(record, dict) or record.get("head") != head or record.get("scope") != "production"
                    or not all(isinstance(record.get(key), str) and record[key].strip()
                               for key in ("project", "contract", "operation"))):
                raise ValueError("Expected production operation results for the reviewed revision")
            group = record["project"], record["contract"], record["operation"]
            registration, outcome = record.get("registration"), record.get("outcome")
            if (registration not in ("default", "replacement") or outcome not in ("granted", "denied")
                    or type(record.get("authorizations")) is not int or record["authorizations"] != 1
                    or type(record.get("invocations")) is not int or record["invocations"] != int(outcome == "granted")
                    or type(record.get("mutations")) is not int or record["mutations"] < 0
                    or outcome == "denied" and record["mutations"]):
                raise ValueError("Expected one authorization and no invocation or mutation on denial")
            case = registration, outcome
            execution = result.get("executionId")
            if not execution or case in observations[group] or execution in observations[group].values():
                raise ValueError("Expected a distinct passing test for each authorization case")
            observations[group][case] = execution
    if not observations or any(len(cases) != 4 for cases in observations.values()):
        raise ValueError("Expected grant and denial for the default and replacement of each protected operation")
    return [dict(project=project, contract=contract, operation=operation, executions=sorted(cases.values()))
            for (project, contract, operation), cases in sorted(observations.items())]


class Layout:
    """Source, ownership and extension evidence from a single revision."""

    def __init__(self, texts: dict[str, str], *, protected: tuple[ProtectedContract, ...] = ()):
        self.sources = {path: COMMENT_OR_LITERAL.sub(blank, text) for path, text in texts.items()
                        if is_production(path) or is_backend_file(path)}
        self.catalogs = {word for path, text in texts.items() if path.endswith("EXTENSION_POINTS.md")
                         for word in re.findall(r"\w+", text)}
        folders = defaultdict(list)
        links = defaultdict(set)
        for path, text in sorted(texts.items()):
            if path.endswith(".csproj"):
                project = Project.parse(path, text)
                folders[project.path.parent].append(project)
                for source, link in project.links:
                    links[source].add((path, link))
        self.owners = {}
        self.linked = {}
        self.unresolved = {}
        self.subjects = {}
        self.declarations = defaultdict(list)
        self.symbols = {}
        for path, source in self.sources.items():
            projects = next((folders[folder] for folder in PurePosixPath(path).parents if folder in folders), [])
            self.owners[path] = projects[0] if len(projects) == 1 else None
            if not projects and is_backend_test(path) and path in links:
                self.linked[path] = sorted(links[path])
            elif len(projects) != 1:
                self.unresolved[path] = ", ".join(str(project.path) for project in projects) or "No enclosing project"
            self.subjects[path] = tuple(declarations(source))
            owner = self.owners[path]
            for subject in self.subjects[path]:
                keys = [(subject.namespace, subject.name)]
                if owner and (subject.namespace == owner.root or subject.namespace.startswith(owner.root + ".")):
                    keys.append(("~" + subject.namespace[len(owner.root):], subject.name))
                # Multiple declarations with the same name in one file are ambiguous for a split.
                identity = path, subject.name
                self.symbols[identity] = keys if identity not in self.symbols else []
                for key in keys:
                    self.declarations[key].append(path)

        # Match the entire fixture before stripping comments, literals or generated sources.
        self.protected = {(proof.project, proof.namespace, proof.name)
                          for proof in protected if proof.inputs == texts.items()}

        production = {path: source for path, source in self.sources.items() if is_production(path)}
        self.subtypes = subtypes(production)
        self.slices = defaultdict(dict)
        for path in production:
            if path.endswith("Endpoint.cs") and (owner := self.owners[path]):
                folder = PurePosixPath(path).parent
                self.slices[folder.parent][owner.namespace(folder)] = folder

    @property
    def linked_owners(self) -> dict[str, list[str]]:
        return {source: sorted({project for project, _ in links}) for source, links in sorted(self.linked.items())}

    def operation_declaration(self, project: str, contract: str, operation: str, *,
                              for_proof: bool) -> tuple[str, str, str] | None:
        # A dot can separate namespaces or nested types. Resolve the name against
        # the tested project and require a single interpretation across all parts.
        parts = contract.split(".")
        candidates = {}
        for index in range(len(parts)):
            key = ".".join(parts[:index]), ".".join(parts[index:])
            for path in self.declarations.get(key, []):
                if is_production(path) and (owner := self.owners[path]) and str(owner.path) == project:
                    candidates.setdefault(key, set()).add(path)
        if len(candidates) > 1:
            raise ValueError(f"{project}: ambiguous protected contract {contract}")
        if not candidates:
            return None
        (namespace, name), paths = next(iter(candidates.items()))
        # Match a method declaration directly inside the interface. An invocation in
        # a default implementation or a member of a nested type is not that method.
        method = re.compile(r"(?:^|[;}])\s*(?:\[[^\]]+\]\s*)*(?:(?:public|new|abstract|unsafe)\s+)*"
                            r"(?!(?:record|class|interface|struct|delegate|enum)\b)"
                            r"(?:global::)?(?:[\w.]+(?:\s*<[^;{}=]+>)?|\([^;{}=]+\))[\[\]?]*\s+@?"
                            + re.escape(operation) + r"\s*(?:<[^;{}()=]+>)?\s*\(")
        exposed = False
        declared = None
        for path in sorted(paths):
            source = self.sources[path]
            for subject, match in zip(self.subjects[path], TYPE.finditer(source), strict=True):
                modifiers = match["modifiers"].split()
                if (subject.file_local or subject.namespace != namespace or subject.name != name or match["kind"] != "interface"
                        or (for_proof and "partial" not in modifiers)):
                    continue
                # Top-level interfaces default to internal. A nested type can default to private.
                exposed |= bool(subject.contract) or "." not in name
                if source[match.end():match.end() + 1] != "{":
                    continue
                body = source[match.end() + 1:block_end(source, match.end())]
                if any(body[:member.end()].count("{") == body[:member.end()].count("}") for member in method.finditer(body)):
                    declared = path
        if not declared or (for_proof and not exposed):
            return None
        return namespace, name, declared

    def implementations(self, name: str) -> list[str]:
        """Include indirect implementations through an abstract base."""
        found, names = set(), [name]
        while names:
            new = self.subtypes.get(names.pop(), set()) - found
            found |= new
            names += [type_name for type_name, _, _ in new]
        return [path for _, path, concrete in found if concrete]

    def earns_its_place(self, name: str, path: str) -> bool:
        implementations = self.implementations(name)
        return (len(implementations) > 1
                or any(self.owners[other] != self.owners[path] for other in implementations)
                or name in self.catalogs)


def subtypes(sources: dict[str, str]) -> dict[str, set[tuple[str, str, bool]]]:
    """For each base type name, the types that name it as a base: their name and file, and whether they are concrete."""
    found = {}
    for path, source in sources.items():
        for declaration in TYPE.finditer(source):
            _, colon, bases = CONSTRAINTS.sub("", without_nested(declaration["rest"])).partition(":")
            concrete = "abstract" not in declaration["modifiers"] and declaration["kind"] not in {"interface", "enum"}
            for base in re.findall(r"\w+", bases) if colon else ():
                if base != declaration["name"]:
                    found.setdefault(base, set()).add((declaration["name"], path, concrete))
    return found


def without_nested(declaration: str) -> str:
    """Drops constructor parameters and type arguments, which can name an interface without implementing it."""
    while (shorter := NESTED.sub("", declaration)) != declaration:
        declaration = shorter
    return declaration


finding_order = attrgetter("path", "rule", "subject", "observed")


def findings(layout: Layout) -> list[Finding]:
    return sorted((item for path in layout.sources for item in check_source(layout, path)), key=finding_order)


def check_folder(layout: Layout, path: str, owner: str, groups: tuple[str, ...], expected: str | None) -> Iterator[Finding]:
    subjects = layout.subjects[path]
    if not subjects:
        namespace = NAMESPACE.search(layout.sources[path])
        subjects = [Declaration(namespace[1] if namespace else "", PurePosixPath(path).stem)]
    for subject in subjects:
        actual, name = subject.namespace, subject.name
        if groups and groups[0] in TYPE_FOLDERS:
            yield Finding(path, "root-group", owner, name, groups[0],
                          f"Move {name} under its capability. Keep {groups[0]}/ local to that capability if useful.")
        if expected and actual != expected and (actual or layout.subjects[path]):
            yield Finding(path, "namespace", owner, name, f"{actual or '<global>'} -> {expected}",
                          f"The namespace is {actual or '<global>'}, but the folder says {expected}.")


def check_source(layout: Layout, path: str) -> Iterator[Finding]:
    project = layout.owners[path]
    owner = str(project.path) if project else None
    folder = PurePosixPath(path).parent
    if is_backend_file(path):
        if path in layout.unresolved:
            yield Finding(path, "ownership", None, path, layout.unresolved[path],
                          "Review the enclosing projects or identify the test projects that compile this shared file.")
        elif path in layout.linked:
            # A shared file has no single project-relative namespace. Check the logical path in each project.
            for consumer, link in layout.linked[path]:
                yield from check_folder(layout, path, consumer, PurePosixPath(link).parent.parts, None)
        else:
            yield from check_folder(layout, path, owner, folder.relative_to(project.path.parent).parts,
                                    project.namespace(folder))

    if not is_production(path):
        return
    source = layout.sources[path]
    # Keep the existing import guard until the semantic check covers endpoint access.
    siblings = layout.slices.get(folder.parent, {})
    if project and project.namespace(folder) in siblings:
        for used in set(USING.findall(source)):
            if used in siblings and siblings[used] != folder:
                yield Finding(path, "sibling-import", owner, PurePosixPath(path).stem, used,
                              f"This slice uses the slice {siblings[used]}. Move what both need to {folder.parent}.")
    for subject in layout.subjects[path]:
        if not (name := subject.contract):
            continue
        if not subject.file_local and (owner, subject.namespace, subject.name) in layout.protected:
            continue
        if not layout.earns_its_place(name, path):
            yield Finding(path, "interface", owner, subject.name, name,
                          f"{name} has no proven consumer boundary. Use the class directly, document the "
                          "extension point or show the protected registration and denial tests.")


def split_origin(base: Layout, head: Layout, destinations: dict[str, str], item: Finding) -> str | None:
    """Try exact, then project-relative identity. A surviving declaration retains its own history."""
    for key in head.symbols.get((item.path, item.subject), []):
        paths = base.declarations.get(key, [])
        if not paths:
            continue
        if len(paths) != 1 or len(head.declarations[key]) != 1:
            return None
        original = paths[0]
        if (original, item.subject) in head.symbols or (destinations.get(original), item.subject) in head.symbols:
            return None
        return original
    return None


def changes(base: Layout, head: Layout, moved: dict[str, str]) -> list[Finding]:
    """Pair each previous finding at most once. Never give a copy its source's history."""
    # Several projects can place the same test file differently at the same time.
    prior = Counter((item.path, item.identity, item.owner if item.path in base.linked else None)
                    for item in findings(base))
    destinations = {old: new for new, old in moved.items()}
    result = []
    for item in findings(head):
        previous = moved.get(item.path, item.path)
        if previous in head.sources:
            previous = item.path
        consumer = moved.get(item.owner, item.owner) if item.path in head.linked else None
        key = previous, item.identity, consumer
        if not prior[key] and (origin := split_origin(base, head, destinations, item)):
            key = origin, item.identity, consumer
        if prior[key]:
            prior[key] -= 1
        else:
            result.append(item)
    return result


def read_layouts(commits: list[str], *, base_operations=(), head_operations=()) -> Iterator[Layout]:
    trees = []
    for commit in commits:
        tree = blobs(commit)
        sources = {path for path in tree if is_production(path) or is_backend_file(path)}
        folders = {parent for path in sources for parent in PurePosixPath(path).parents}
        trees.append({path: blob for path, (blob, _) in tree.items() if path in sources
                      or (path.endswith(".csproj") and is_backend_test(path))
                      or (path.endswith((".csproj", "EXTENSION_POINTS.md")) and PurePosixPath(path).parent in folders)})
    texts = read_blobs(sorted({blob for tree in trees for blob in tree.values()}), errors="surrogateescape")
    for index, (commit, tree) in enumerate(zip(commits, trees)):
        for path, blob in tree.items():
            if re.search(r"[\udc80-\udcff]", texts[blob]):
                raise ValueError(f"{commit}:{path} is not valid UTF-8")
        inputs = {path: texts[blob] for path, blob in tree.items()}
        operations = head_operations if index == len(commits) - 1 else base_operations
        layout = Layout(inputs)
        for item in operations:
            declaration = layout.operation_declaration(item["project"], item["contract"], item["operation"],
                                                       for_proof=True)
            if not declaration:
                raise ValueError("Protected results do not identify a declared operation in the tested project")
            namespace, name, _ = declaration
            layout.protected.add((item["project"], namespace, name))
        yield layout


def revision(ref: str) -> str:
    return git("rev-parse", "--verify", "--end-of-options", f"{ref}^{{commit}}").decode().strip()


def proof_for(paths: list[str] | None, commit: str | None) -> list[dict]:
    if not paths:
        return []
    if not commit or len(paths) != 1:
        raise ValueError("Supply one protected results file per reviewed revision")
    return protected_operations(paths[0], commit)


def add_protected_arguments(parser: argparse.ArgumentParser) -> None:
    parser.add_argument("--protected-results", action="append", help="Passing production authorization tests in TRX format at head.")
    parser.add_argument("--base-protected-results", action="append", help="Passing authorization tests at the base revision.")


def lost_protection(current: Layout, before: list[dict], after: list[dict]) -> Iterator[Finding]:
    def keys(records):
        return {(item["project"], item["contract"], item["operation"]) for item in records}

    for project, contract, operation in sorted(keys(before) - keys(after)):
        # A surviving method can lose its generated protection when the type stops being partial.
        if declared := current.operation_declaration(project, contract, operation, for_proof=False):
            _, _, path = declared
            yield Finding(path, "protection", project, f"{contract}.{operation}", "Missing current authorization results",
                          "Verify the remaining operation with both registrations and both authorization outcomes.")


def review(head: str, base: str | None, *, protected_results=None, base_protected_results=None) -> dict:
    operations = proof_for(protected_results, head)
    previous_operations = proof_for(base_protected_results, base)
    if base is None:
        current, = read_layouts([head], head_operations=operations)
        result = findings(current)
    else:
        previous, current = read_layouts([base, head], base_operations=previous_operations, head_operations=operations)
        result = changes(previous, current, moves(base, head))
        result.extend(lost_protection(current, previous_operations, operations))
        result.sort(key=finding_order)
    return {"mode": "full" if base is None else "change", "head": head, "base": base,
            "linkedOwners": current.linked_owners, "protected": operations, "baseProtected": previous_operations,
            "findings": [asdict(item) for item in result]}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--base", help="Report new findings compared with this revision.")
    mode.add_argument("--full", action="store_true", help="Report all findings at the head revision.")
    parser.add_argument("--head", default="HEAD")
    add_protected_arguments(parser)
    parser.add_argument("--json", action="store_true", help="Write structured evidence instead of CI annotations.")
    arguments = parser.parse_args()
    try:
        head = revision(arguments.head)
        base = None if arguments.full else revision(arguments.base)
        report = review(head, base, protected_results=arguments.protected_results,
                        base_protected_results=arguments.base_protected_results)
    except (ValueError, OSError, ElementTree.ParseError, subprocess.CalledProcessError) as error:
        print(f"Layout check incomplete: {error}", file=sys.stderr)
        return 2

    if arguments.json:
        print(json.dumps(report, indent=2))
    else:
        for item in report["findings"]:
            print(f"::error file={item['path']}::[{item['rule']}] {item['subject']} ({item['owner'] or 'unresolved'}) "
                  f"{item['observed']}. {item['advice']}")
    return 1 if report["findings"] else 0


if __name__ == "__main__":
    sys.exit(main())
