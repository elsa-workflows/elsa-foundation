#!/usr/bin/env python3
"""Fail a pull request that breaks the module layout of ADR 0103 or adds an interface nothing needs.

A module that follows the layout has no folder named after a kind of type. The folder, namespace and slice rules apply to
those modules only, so a module starts to be checked when it moves and there is no list to maintain. Every rule compares
the head with the base and reports only what the change adds.
"""

from __future__ import annotations

import argparse
from pathlib import PurePosixPath
import re
import sys

from new_mess import COMMENT_OR_LITERAL, blank, blobs, is_production, moves, read_blobs

TYPE_FOLDERS = {"Models", "Services", "Contracts", "Helpers", "Extensions", "Requests", "Endpoints"}
# Puts the modules together into one package for apps, so it may reference them. It moves next to hosts/ in the freeze.
COMPOSITION = "extensions/Hosting/"
MODULE = re.compile(r"^(?!server/|studio/)(?:[^/]+/src|[^/]+)/[^/]+/")
NAMESPACE = re.compile(r"^namespace\s+([\w.]+)", re.MULTILINE)
USING = re.compile(r"^using\s+(?:static\s+)?([\w.]+);", re.MULTILINE)
ROOT_NAMESPACE = re.compile(r"<RootNamespace>\s*([\w.]+)\s*</RootNamespace>")
REFERENCE = re.compile(r"<ProjectReference\s[^>]*Include=\"([^\"]+)\"")
INTERFACE = re.compile(r"^[ \t]*(?:public|internal)\s+(?:partial\s+)?interface\s+(I[A-Z]\w*)", re.MULTILINE)
TYPE = re.compile(r"\b(?P<abstract>abstract\s+(?:partial\s+)?)?(?P<kind>interface|class|record(?:\s+(?:class|struct))?|struct)\s+"
                  r"(?P<name>\w+)(?P<rest>[^;{]*)")
CONSTRAINTS = re.compile(r"\bwhere\s.*", re.DOTALL)
NESTED = re.compile(r"\([^()]*\)|<[^<>]*>")


def module_of(path: str) -> str | None:
    match = MODULE.match(path)
    return match[0] if match else None


class Layout:
    """The production code, projects and extension-point catalogs of one commit."""

    def __init__(self, texts: dict[str, str]):
        self.sources = {path: COMMENT_OR_LITERAL.sub(blank, text) for path, text in texts.items() if is_production(path)}
        self.projects = {path: text for path, text in texts.items() if path.endswith(".csproj")}
        self.catalogs = "\n".join(text for path, text in texts.items() if path.endswith("EXTENSION_POINTS.md"))
        self.project_folders = {str(PurePosixPath(path).parent): path for path in self.projects}
        self.subtypes = subtypes(self.sources)
        self.slices = {str(PurePosixPath(path).parent) for path in self.sources if path.endswith("Endpoint.cs")}

    def namespace(self, path: str) -> str | None:
        match = NAMESPACE.search(self.sources[path])
        return match[1] if match else None

    def project_of(self, folder: PurePosixPath) -> PurePosixPath | None:
        return next((PurePosixPath(self.project_folders[str(parent)]) for parent in (folder, *folder.parents)
                     if str(parent) in self.project_folders), None)

    def expected_namespace(self, folder: PurePosixPath) -> str | None:
        project = self.project_of(folder)
        if project is None:
            return None
        root = ROOT_NAMESPACE.search(self.projects[str(project)])
        return ".".join([root[1] if root else project.stem, *folder.relative_to(project.parent).parts])

    def references(self, path: str) -> set[str]:
        """The projects a project references, as repository paths."""
        found = set()
        for include in REFERENCE.findall(self.projects[path]):
            parts = list(PurePosixPath(path).parent.parts)
            for part in include.replace("\\", "/").split("/"):
                parts = parts[:-1] if part == ".." else [*parts, part]
            found.add("/".join(parts))
        return found

    def interfaces(self) -> dict[str, str]:
        return {name: path for path, source in self.sources.items() for name in INTERFACE.findall(source)}

    def implementations(self, name: str) -> list[str]:
        """The file of each concrete production type that implements the interface, directly or through a base type."""
        found, names = set(), [name]
        while names:
            new = self.subtypes.get(names.pop(), set()) - found
            found |= new
            names += [type_name for type_name, _, _ in new]
        return [path for _, path, concrete in found if concrete]

    def earns_its_place(self, name: str, path: str) -> bool:
        """A choice of implementations, a port that another project implements, or a documented extension point."""
        implementations = self.implementations(name)
        project = self.project_of(PurePosixPath(path).parent)
        return (len(implementations) > 1
                or any(self.project_of(PurePosixPath(other).parent) != project for other in implementations)
                or re.search(rf"\b{name}\b", self.catalogs) is not None)


def subtypes(sources: dict[str, str]) -> dict[str, set[tuple[str, str, bool]]]:
    """For each base type name, the types that name it as a base: their name and file, and whether they are concrete."""
    found = {}
    for path, source in sources.items():
        for declaration in TYPE.finditer(source):
            _, colon, bases = CONSTRAINTS.sub("", without_nested(declaration["rest"])).partition(":")
            concrete = not declaration["abstract"] and declaration["kind"] != "interface"
            for base in re.findall(r"\w+", bases) if colon else ():
                if base != declaration["name"]:
                    found.setdefault(base, set()).add((declaration["name"], path, concrete))
    return found


def without_nested(declaration: str) -> str:
    """Drops constructor parameters and type arguments, which can name an interface without implementing it."""
    while (shorter := NESTED.sub("", declaration)) != declaration:
        declaration = shorter
    return declaration


def type_folder(path: str) -> str | None:
    return next((part for part in PurePosixPath(path).parent.parts if part in TYPE_FOLDERS), None) if module_of(path) else None


def find_problems(base: Layout, head: Layout, moved: dict[str, str]) -> list[tuple[str, str]]:
    problems = []
    old_modules = {module_of(path) for path in head.sources if type_folder(path) and type_folder(moved.get(path, path))
                   and moved.get(path, path) in base.sources}
    for path in sorted(head.sources):
        module = module_of(path)
        if module is None or module in old_modules:
            continue
        if folder := type_folder(path):
            problems.append((path, f"{folder}/ is named after a kind of type. Name the folder after what the code does."))
            continue
        check_source(base, head, moved.get(path, path), path, problems)
    for path in sorted(head.projects):
        if is_production(path + ".cs"):
            check_references(base, head, moved.get(path, path), path, problems)
    known = base.interfaces()
    for name, path in sorted(head.interfaces().items()):
        if name not in known and not head.earns_its_place(name, path):
            problems.append((path, f"{name} has at most one implementation, in its own project, and is in no "
                                   "EXTENSION_POINTS.md. Use the class itself."))
    return problems


def check_source(base: Layout, head: Layout, before: str, path: str, problems: list[tuple[str, str]]) -> None:
    folder = PurePosixPath(path).parent
    expected, actual = head.expected_namespace(folder), head.namespace(path)
    unchanged = (before in base.sources and base.namespace(before) == actual
                 and base.expected_namespace(PurePosixPath(before).parent) == expected)
    if expected and actual and actual != expected and not unchanged:
        problems.append((path, f"The namespace is {actual}, but the folder says {expected}."))
    if str(folder) not in head.slices:
        return
    siblings = {head.expected_namespace(PurePosixPath(other)): other for other in head.slices
                if other != str(folder) and PurePosixPath(other).parent == folder.parent}
    known = USING.findall(base.sources.get(before, ""))
    for used in USING.findall(head.sources[path]):
        if used in siblings and used not in known:
            problems.append((path, f"This slice uses the slice {siblings[used]}. Move what both need to {folder.parent}."))


def check_references(base: Layout, head: Layout, before: str, path: str, problems: list[tuple[str, str]]) -> None:
    known = {PurePosixPath(reference).stem for reference in base.references(before)} if before in base.projects else set()
    for reference in sorted(head.references(path)):
        name = PurePosixPath(reference).stem
        if name in known or not reference.startswith("extensions/") or module_of(reference) == module_of(path):
            continue
        if path.startswith("essentials/"):
            problems.append((path, f"The foundation and the engine cannot reference a module, and {name} is in one."))
        elif path.startswith("extensions/") and not path.startswith(COMPOSITION) and not name.endswith(".Core"):
            problems.append((path, f"A module uses another module through its .Core project, and {name} is not one."))


def compare(base_commit: str, head_commit: str) -> list[tuple[str, str]]:
    trees = [{path: blob for path, (blob, _) in blobs(commit).items()
              if is_production(path) or is_production(path + ".cs") and path.endswith((".csproj", "/EXTENSION_POINTS.md"))}
             for commit in (base_commit, head_commit)]
    texts = read_blobs(sorted({blob for tree in trees for blob in tree.values()}))
    base, head = (Layout({path: texts[blob] for path, blob in tree.items()}) for tree in trees)
    return find_problems(base, head, moves(base_commit, head_commit))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True)
    parser.add_argument("--head", default="HEAD")
    arguments = parser.parse_args()
    problems = compare(arguments.base, arguments.head)
    for path, problem in problems:
        print(f"::error file={path}::{problem}")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
