#!/usr/bin/env python3
"""Fail a pull request that adds mess: unused types, copied methods, oversized source files and large binaries.

Every rule compares the head with the base, so existing mess never fails a pull request and there is no baseline file to
maintain. The C# rules read production code only and work on names, not symbols: a type counts as used when its name
appears anywhere else in production code, a project or configuration file, or an EXTENSION_POINTS.md catalog. Files under
docs, specs, prototypes, tools and tests don't count. That misses some unused types, but reports few that are in use.
"""

from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from pathlib import Path
import re
import subprocess
import sys

MAX_SOURCE_LINES = 1000
MAX_FILE_BYTES = 2 * 1024 * 1024
MIN_COPIED_LINES = 8
MIN_COPIED_CHARACTERS = 200

PRODUCTION = re.compile(r"^(?!(tools|samples|specs|e2e-tests)/)([^/]+/)*?(src|studio|apps)/")
NOT_PRODUCTION = re.compile(r"/(tests?|Migrations|[Tt]emplates|Testing)/|\.Testing/|\.Designer\.cs$|\.g\.cs$")
MENTIONS = re.compile(r"\.(csproj|props|targets|json|razor)$|/EXTENSION_POINTS\.md$")
NOT_MENTIONS = re.compile(r"/tests?/|/packages\.lock\.json$|^(docs|specs|tools)/")

COMMENT = r'//[^\n]*|/\*[\s\S]*?\*/'
LITERAL = r'"""[\s\S]*?"""|@"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|\'(?:\\.|[^\'\\\n])+\''
COMMENT_OR_LITERAL = re.compile(f"(?P<literal>{LITERAL})|{COMMENT}")
SPACE_OR_LITERAL = re.compile(f"(?P<literal>{LITERAL})|\\s+")
WORD = re.compile(r"[A-Za-z_]\w*")
TYPE = re.compile(
    r"^[ \t]*(?:(?:public|internal|private|protected|file|sealed|static|abstract|partial|readonly|unsafe|ref)\s+)*"
    r"(?:class|record struct|record class|record|struct|interface|enum)\s+([A-Z]\w*)([^;{]*)", re.MULTILINE)
METHOD = re.compile(
    r"^[ \t]*(?:(?:public|internal|private|protected|static|async|override|virtual|sealed)\s+)+"
    r"[\w<>\[\]?,. ()]+?\s(\w+)(?:<[^>(]*>)?\s*\([^;{}]*?\)\s*(?:where[^{;]*?)?\{", re.MULTILINE)
EXTENSION_METHOD = re.compile(r"\(\s*this\s")
# Found by reflection, so nothing in production names them.
DISCOVERED = re.compile(r"\b\w*(Feature|FeatureBase|Endpoint\w*|Activity|ActivityBase|DbContext\w*|Module|Upcaster)\b"
                        r"|\bI(Command|Event|Request)Handler\b"
                        r"|\bIEntityTypeConfiguration\b|\bIDesignTimeDbContextFactory\b|\bJsonSerializerContext\b")


def is_production(path: str) -> bool:
    return path.endswith(".cs") and bool(PRODUCTION.match(path)) and not NOT_PRODUCTION.search(path)


def is_mention(path: str) -> bool:
    return bool(MENTIONS.search(path)) and not NOT_MENTIONS.search(path)


def blank(match: re.Match[str]) -> str:
    return re.sub(r"[^\n]", " ", match[0])


def without_comments(source: str) -> str:
    return COMMENT_OR_LITERAL.sub(lambda match: match["literal"] or blank(match), source)


class SourceFile:
    def __init__(self, path: str, text: str):
        self.path = path
        self.lines = text.count("\n") + (not text.endswith("\n"))
        self.types: list[str] = []
        self.methods: list[tuple[str, str]] = []
        if not is_production(path):
            self.words = Counter(set(WORD.findall(text)))
            return
        code = without_comments(text)
        # Same length as code, so a position in one is a position in the other.
        structure = COMMENT_OR_LITERAL.sub(blank, text)
        self.words = Counter(WORD.findall(code))
        has_extension_methods = bool(EXTENSION_METHOD.search(structure))
        for match in TYPE.finditer(structure):
            preceded_by_attribute = structure[:match.start()].rstrip().endswith("]")
            if not (preceded_by_attribute or has_extension_methods or DISCOVERED.search(match[1] + match[2])):
                self.types.append(match[1])
        for match in METHOD.finditer(structure):
            start = match.end() - 1
            body = code[start:block_end(structure, start)]
            normalized = SPACE_OR_LITERAL.sub(lambda part: part["literal"] or "", body)
            if body.count("\n") >= MIN_COPIED_LINES and len(normalized) >= MIN_COPIED_CHARACTERS:
                self.methods.append((match[1], normalized))


def block_end(structure: str, start: int) -> int:
    depth = 0
    for index in range(start, len(structure)):
        if structure[index] == "{":
            depth += 1
        elif structure[index] == "}":
            depth -= 1
            if depth == 0:
                return index
    return len(structure)


class Tree:
    def __init__(self, files: dict[str, SourceFile]):
        self.files = files
        self.words: Counter[str] = Counter()
        self.declared: Counter[str] = Counter()
        self.copies: defaultdict[str, list[tuple[str, str]]] = defaultdict(list)
        for file in files.values():
            self.words.update(file.words)
            self.declared.update(file.types)
            for name, body in file.methods:
                self.copies[body].append((file.path, name))

    def is_unused(self, name: str) -> bool:
        return self.declared[name] == 1 and self.words[name] == 1


def find_mess(base: Tree, head: Tree, base_sizes: dict[str, int], head_sizes: dict[str, int],
              moved: dict[str, str]) -> list[tuple[str, str]]:
    mess = []
    for path, file in sorted(head.files.items()):
        for name in file.types:
            if head.is_unused(name) and not base.is_unused(name):
                mess.append((path, f"{name} is not used by any production code. Delete it, or use it."))
        before = base.files.get(moved.get(path, path))
        if is_production(path) and file.lines > MAX_SOURCE_LINES and (before is None or before.lines <= MAX_SOURCE_LINES):
            mess.append((path, f"The file now has {file.lines} lines; the limit is {MAX_SOURCE_LINES}. Split it by responsibility."))
    for body, copies in head.copies.items():
        if len(copies) > max(1, len(base.copies.get(body, []))):
            places = ", ".join(sorted({path for path, _ in copies}))
            mess.append((copies[-1][0], f"{copies[-1][1]} has the same body in {len(copies)} places: {places}. Share one."))
    for path, size in sorted(head_sizes.items()):
        if size > MAX_FILE_BYTES >= base_sizes.get(moved.get(path, path), 0):
            mess.append((path, f"The file is {size:,} bytes; the limit is {MAX_FILE_BYTES:,}. Attach it to a release or CI run instead."))
    return mess


def git(*arguments: str, stdin: bytes | None = None) -> bytes:
    return subprocess.run(["git", *arguments], input=stdin, stdout=subprocess.PIPE, check=True).stdout


def blobs(commit: str) -> dict[str, tuple[str, int]]:
    result = {}
    for entry in git("ls-tree", "-r", "-l", "-z", commit).decode().split("\0")[:-1]:
        details, path = entry.split("\t", 1)
        _, kind, blob, size = details.split()
        if kind == "blob":
            result[path] = (blob, int(size))
    return result


def read_blobs(ids: list[str], *, errors: str = "replace") -> dict[str, str]:
    output = git("cat-file", "--batch", stdin="\n".join(ids).encode())
    result, position = {}, 0
    for blob in ids:
        end = output.index(b"\n", position)
        size = int(output[position:end].split()[2])
        result[blob] = output[end + 1:end + 1 + size].decode("utf-8-sig", errors=errors)
        position = end + 1 + size + 1
    return result


def compare(base_commit: str, head_commit: str) -> list[tuple[str, str]]:
    base_blobs, head_blobs = blobs(base_commit), blobs(head_commit)
    wanted = {(path, blob) for tree in (base_blobs, head_blobs) for path, (blob, _) in tree.items()
              if is_production(path) or is_mention(path)}
    texts = read_blobs(sorted({blob for _, blob in wanted}))
    parsed = {(path, blob): SourceFile(path, texts[blob]) for path, blob in wanted}

    def tree(source: dict[str, tuple[str, int]]) -> Tree:
        return Tree({path: parsed[path, blob] for path, (blob, _) in source.items() if (path, blob) in parsed})

    return find_mess(tree(base_blobs), tree(head_blobs), sizes(base_blobs), sizes(head_blobs), moves(base_commit, head_commit))


def sizes(tree_blobs: dict[str, tuple[str, int]]) -> dict[str, int]:
    return {path: size for path, (_, size) in tree_blobs.items()}


def moves(base_commit: str, head_commit: str) -> dict[str, str]:
    """Maps each moved file's path in the head to its path in the base."""
    fields = git("diff", "--name-status", "-z", "-M", "--diff-filter=R", "-l0", base_commit, head_commit).decode().split("\0")[:-1]
    return {new: old for _, old, new in zip(*[iter(fields)] * 3)}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True)
    parser.add_argument("--head", default="HEAD")
    arguments = parser.parse_args()
    mess = compare(arguments.base, arguments.head)
    for path, problem in mess:
        print(f"::error file={path}::{problem}")
    return 1 if mess else 0


if __name__ == "__main__":
    sys.exit(main())
