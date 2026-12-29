#!/usr/bin/env python3
"""Check ADR 0103 per declaration, in a change or across a complete revision."""

from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from collections.abc import Iterator
from dataclasses import asdict, dataclass
import json
from pathlib import PurePosixPath
import re
import subprocess
import sys
from xml.etree import ElementTree

from new_mess import COMMENT_OR_LITERAL, blank, blobs, block_end, git, is_production, moves, read_blobs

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


@dataclass(frozen=True)
class Project:
    path: PurePosixPath
    root: str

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
        return cls(project, next(iter(roots), project.stem))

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
        name = match["name"] + arity
        qualified = ".".join([parent for _, parent in containers] + [name])
        exposed = {"public", "internal"}.intersection(match["modifiers"].split())
        contract = match["kind"] == "interface" and exposed and re.match(r"I[A-Z]", name)
        yield Declaration(namespace, qualified, match["name"] if contract else None)
        if source[match.end():match.end() + 1] == "{":
            containers.append((block_end(source, match.end()), name))


class Layout:
    """Source, ownership and extension evidence from a single revision."""

    def __init__(self, texts: dict[str, str]):
        self.sources = {path: COMMENT_OR_LITERAL.sub(blank, text) for path, text in texts.items()
                        if is_production(path) or is_backend_file(path)}
        self.catalogs = {word for path, text in texts.items() if path.endswith("EXTENSION_POINTS.md")
                         for word in re.findall(r"\w+", text)}
        folders = defaultdict(list)
        for path, text in sorted(texts.items()):
            if path.endswith(".csproj"):
                project = Project.parse(path, text)
                folders[project.path.parent].append(project)
        self.owners = {}
        self.unresolved = {}
        self.subjects = {}
        self.declarations = defaultdict(list)
        self.symbols = {}
        for path, source in self.sources.items():
            projects = next((folders[folder] for folder in PurePosixPath(path).parents if folder in folders), [])
            self.owners[path] = projects[0] if len(projects) == 1 else None
            if len(projects) != 1:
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

        production = {path: source for path, source in self.sources.items() if is_production(path)}
        self.subtypes = subtypes(production)
        self.slices = defaultdict(dict)
        for path in production:
            if path.endswith("Endpoint.cs") and (owner := self.owners[path]):
                folder = PurePosixPath(path).parent
                self.slices[folder.parent][owner.namespace(folder)] = folder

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


def findings(layout: Layout) -> list[Finding]:
    return sorted((item for path in layout.sources for item in check_source(layout, path)),
                  key=lambda item: (item.path, item.rule, item.subject, item.observed))


def check_source(layout: Layout, path: str) -> Iterator[Finding]:
    project = layout.owners[path]
    owner = str(project.path) if project else None
    folder = PurePosixPath(path).parent
    if is_backend_file(path):
        if not project:
            yield Finding(path, "ownership", None, path, layout.unresolved[path],
                          "Identify a single owning project for this file.")
        else:
            groups = folder.relative_to(project.path.parent).parts
            expected = project.namespace(folder)
            subjects = layout.subjects[path]
            if not subjects:
                namespace = NAMESPACE.search(layout.sources[path])
                subjects = [Declaration(namespace[1] if namespace else "", PurePosixPath(path).stem)]
            for subject in subjects:
                actual, name = subject.namespace, subject.name
                if groups and groups[0] in TYPE_FOLDERS:
                    yield Finding(path, "root-group", owner, name, groups[0],
                                  f"Move {name} under its capability. Keep {groups[0]}/ local to that capability if useful.")
                if actual != expected and (actual or layout.subjects[path]):
                    yield Finding(path, "namespace", owner, name, f"{actual or '<global>'} -> {expected}",
                                  f"The namespace is {actual or '<global>'}, but the folder says {expected}.")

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
        if (name := subject.contract) and not layout.earns_its_place(name, path):
            yield Finding(path, "interface", owner, subject.name, name,
                          f"{name} has at most one implementation, in its own project, and is in no "
                          "EXTENSION_POINTS.md. Use the class itself.")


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
    prior = Counter((item.path, item.identity) for item in findings(base))
    destinations = {old: new for new, old in moved.items()}
    result = []
    for item in findings(head):
        previous = moved.get(item.path, item.path)
        if previous in head.sources:
            previous = item.path
        key = previous, item.identity
        if not prior[key] and (origin := split_origin(base, head, destinations, item)):
            key = origin, item.identity
        if prior[key]:
            prior[key] -= 1
        else:
            result.append(item)
    return result


def read_layouts(commits: list[str]) -> Iterator[Layout]:
    trees = []
    for commit in commits:
        tree = blobs(commit)
        sources = {path for path in tree if is_production(path) or is_backend_file(path)}
        folders = {parent for path in sources for parent in PurePosixPath(path).parents}
        trees.append({path: blob for path, (blob, _) in tree.items() if path in sources
                      or (path.endswith((".csproj", "EXTENSION_POINTS.md")) and PurePosixPath(path).parent in folders)})
    texts = read_blobs(sorted({blob for tree in trees for blob in tree.values()}), errors="surrogateescape")
    for commit, tree in zip(commits, trees):
        for path, blob in tree.items():
            if re.search(r"[\udc80-\udcff]", texts[blob]):
                raise ValueError(f"{commit}:{path} is not valid UTF-8")
        yield Layout({path: texts[blob] for path, blob in tree.items()})


def revision(ref: str) -> str:
    return git("rev-parse", "--verify", "--end-of-options", f"{ref}^{{commit}}").decode().strip()


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--base", help="Report new findings compared with this revision.")
    mode.add_argument("--full", action="store_true", help="Report all findings at the head revision.")
    parser.add_argument("--head", default="HEAD")
    parser.add_argument("--json", action="store_true", help="Write structured evidence instead of CI annotations.")
    arguments = parser.parse_args()
    try:
        head = revision(arguments.head)
        if arguments.full:
            base = None
            current, = read_layouts([head])
            result = findings(current)
        else:
            base = revision(arguments.base)
            previous, current = read_layouts([base, head])
            result = changes(previous, current, moves(base, head))
    except (ValueError, OSError, subprocess.CalledProcessError) as error:
        print(f"Layout check incomplete: {error}", file=sys.stderr)
        return 2

    if arguments.json:
        print(json.dumps({"mode": "full" if arguments.full else "change", "head": head, "base": base,
                          "findings": [asdict(item) for item in result]}, indent=2))
    else:
        for item in result:
            print(f"::error file={item.path}::[{item.rule}] {item.subject} ({item.owner or 'unresolved'}) "
                  f"{item.observed}. {item.advice}")
    return 1 if result else 0


if __name__ == "__main__":
    sys.exit(main())
