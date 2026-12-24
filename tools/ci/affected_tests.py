#!/usr/bin/env python3
"""Choose the server test projects affected by a change (issue #3787).

On a pull request to main, test_tiers.py uses the PR diff to narrow the PR-tier shards. The Plan tiers summary
explains the selection. local_tests.py applies the same rules to changes since the merge base, including uncommitted
and untracked files. It defaults to the PR tier.

We look for projects that own or read a changed file, then follow ProjectReference links back to their dependents.
We check project directories, MSBuild imports, linked sources, copied files and paths built with Path.Combine.
For example, a Studio fixture can select a server test that reads it. A prototype script may trigger the Architecture
tests locally even when CI selects no PR shard.

Shared build inputs and CI tooling select the whole tier. So does an unreadable PR diff. If local_tests.py
cannot read the local diff, it can stop before selection.

The search for parent build settings in essentials/tests/Directory.Build.props starts in essentials/. We treat
that whole tree as shared before checking for Markdown, so even a module README there can select every shard.
We can skip this rule only when the entire diff consists of existing .cs files we can trace to one PR or integration
test project under essentials/tests/ (#7055). Other readers and dependents still count.

We can miss a dependency if a test builds a path from variables. The merge queue catches it before it lands: a queue
entry, like a push to main, runs all PR-tier shards without the PR diff filter. CI runs integration and EF
container suites nightly or when requested manually.

Usage:
  affected_tests.py --base <sha> --head <sha> [--rev <sha>]   explain the decision for one range
  affected_tests.py --self-test
"""

from __future__ import annotations

import argparse
import json
import os
import posixpath
import re
import subprocess
import sys
import tempfile
from collections import defaultdict
from collections.abc import Callable
from dataclasses import dataclass, field

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import change_scope  # noqa: E402

SOLUTION = "Elsa.Server.slnx"
CORE_FILTER = "Elsa.Server.Core.slnf"

# Every shard reads these before or while it builds, or they decide what a shard is. A change selects everything.
SHARED_PREFIXES = (".github/", "tools/ci/", "tools/maps/", "tools/architecture/", "tools/solution-filters/")
SHARED_FILES = ("tools/bpmn/restore_evidence.py",)
SHARED_NAMES = ("global.json", "nuget.config", ".editorconfig", "packages.lock.json")
SHARED_SUFFIXES = (".sln", ".slnx", ".globalconfig", ".ruleset")
# A spec's published contracts (change_scope EXCLUDE). The one test that reads one, ManagementApiOperationInventoryTests,
# is in Architecture guards.
CONTRACTS = "specs/*/contracts/**"
# The Studio tree is its own solution (studio/Elsa.Studio.slnx), built and tested by the Studio jobs, and the
# tools/studio probes outside a project are run only by the Studio, Weaver and published-image jobs. No server project
# imports or references them, so such a path no test claims has no server test to select. Their shared build inputs
# (studio/Directory.*, studio/NuGet.config) still select everything: the Extensions' Studio projects import them.
SEPARATE_TREES = ("studio/", "tools/studio/")
PROTOTYPES = "prototypes/"

# A relative path inside an MSBuild file: `../x`, `$(MSBuildThisFileDirectory)../x`, `$(MSBuildProjectDirectory)/../x`.
MSBUILD_PATH = re.compile(r"(?:\$\(MSBuild(?:ThisFile|Project)Directory\)[/\\]?)?(?:\.\.[/\\])+[^\"'<>;|\s]*")
# `$(MSBuildThisFileDirectory)VersionLines.props` in a Directory.* file: a sibling it imports.
MSBUILD_SIBLING = re.compile(r"\$\(MSBuildThisFileDirectory\)([^\"'<>;|\s$]+)")
# Imports can also be plain paths relative to their containing MSBuild file, including a same-directory filename.
MSBUILD_IMPORT = re.compile(r"<Import\b[^>]*\bProject\s*=\s*[\"']([^\"']+)[\"']", re.IGNORECASE)
# A property other than the two directory anchors understood by _resolve may point anywhere.
MSBUILD_INDIRECT_SOURCE = re.compile(
    r"""["'>;]\s*\$\((?!MSBuild(?:ThisFile|Project)Directory\))[\w.-]+\)[^"'<>;]*(?:\.cs(?:proj)?\b|[?*])""", re.I)
TEST_DEFAULTS = "essentials/tests/Directory.Build.props"
PARENT_PROPS_IMPORT = """<Import Project="$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))" />"""
CS_STRING = re.compile(r'(?<![$@\w])"((?:[^"\\\n]|\\.)*)"')
CS_PATH_CALL = re.compile(r"\bPath\.(?:Combine|Join|GetFullPath)\s*\(")
# A repository path following a root, or a source suffix after an interpolation.
CS_INDIRECT_SOURCE = re.compile(r'(?:\}[/\\]*|"[/\\]+)essentials[/\\]+tests\b|\}[^"\n]*\.cs\b', re.I)


class Tree:
    """The files of one commit: the working tree (CI) or a git revision (replaying history)."""

    def __init__(self, files: list[str], read_many: Callable[[list[str]], dict[str, str]]):
        self.files = files
        self.file_set = set(files)
        self.read_many = read_many
        self.dirs = set()
        for path in files:
            directory = posixpath.dirname(path)
            while directory and directory not in self.dirs:
                self.dirs.add(directory)
                directory = posixpath.dirname(directory)

    def read(self, path: str) -> str:
        return self.read_many([path]).get(path, "")

    def exists(self, path: str) -> bool:
        return path in self.file_set or path in self.dirs

    @staticmethod
    def worktree(root: str = ".", include_untracked: bool = False) -> "Tree":
        """The tracked files; with `include_untracked`, also the files git does not ignore (a local run, spec 1251)."""
        command = ["git", "-C", root, "ls-files", "-z"]
        if include_untracked:
            command += ["--cached", "--others", "--exclude-standard"]
        out = subprocess.run(command, capture_output=True, text=True, check=True).stdout
        gone: set[str] = set()
        if include_untracked:
            # A file deleted without `git rm` is still in the index; locally it is as gone as a committed deletion.
            deleted = subprocess.run(["git", "-C", root, "ls-files", "-z", "--deleted"], capture_output=True, text=True,
                                     check=True).stdout
            gone = {path for path in deleted.split("\0") if path}

        def read_many(paths: list[str]) -> dict[str, str]:
            texts = {}
            for path in paths:
                try:
                    with open(os.path.join(root, path), encoding="utf-8", errors="replace") as handle:
                        texts[path] = handle.read()
                except OSError:
                    texts[path] = ""
            return texts
        return Tree(sorted({path for path in out.split("\0") if path} - gone), read_many)

    @staticmethod
    def revision(rev: str, root: str = ".") -> "Tree":
        out = subprocess.run(["git", "-C", root, "ls-tree", "-r", "-z", "--name-only", rev],
                             capture_output=True, text=True, check=True).stdout

        def read_many(paths: list[str]) -> dict[str, str]:
            if not paths:
                return {}
            batch = subprocess.run(["git", "-C", root, "cat-file", "--batch"], capture_output=True, check=True,
                                   input="".join(f"{rev}:{path}\n" for path in paths).encode()).stdout
            texts, offset = {}, 0
            for path in paths:
                header_end = batch.index(b"\n", offset)
                header = batch[offset:header_end].split()
                offset = header_end + 1
                if len(header) < 3 or header[1] != b"blob":
                    texts[path] = ""
                    continue
                size = int(header[2])
                texts[path] = batch[offset:offset + size].decode("utf-8", errors="replace")
                offset += size + 1
            return texts
        return Tree([path for path in out.split("\0") if path], read_many)


@dataclass
class Graph:
    projects: set[str]
    project_dirs: dict[str, list[str]]
    references: dict[str, set[str]]
    # (path, consuming project, places): a consumer reads that file, or the files under that directory, from outside
    # its own directory. A claim on a file, or on a directory that holds no project, places the paths it covers: they
    # select the consumer instead of everything. A broader claim (`essentials/src`, `specs`) adds the consumer but never
    # stops a path it covers from selecting everything.
    claims: list[tuple[str, str, bool]]
    shared_imports: set[str]
    solution: set[str]
    always_built: set[str]
    top_level: set[str]
    # Projects whose csproj names a Markdown file (a packed README, AdditionalFiles). Markdown inside any other project
    # is not a build or test input of that project.
    markdown_projects: set[str] = field(default_factory=set)
    test_lookup_root: str = ""
    test_source_owners: dict[str, str] = field(default_factory=dict)

    def owners(self, path: str) -> list[str]:
        return _owners(self.project_dirs, path)

    def claimants(self, path: str) -> tuple[set[str], bool]:
        """The projects that read this path from outside their directory, and whether one of them places it."""
        consumers, placed = set(), False
        for prefix, consumer, places in self.claims:
            if path == prefix or path.startswith(prefix + "/"):
                consumers.add(consumer)
                placed = placed or places
        return consumers, placed

    def dependents(self, seeds: set[str]) -> set[str]:
        reverse: dict[str, set[str]] = defaultdict(set)
        for project, refs in self.references.items():
            for ref in refs:
                reverse[ref].add(project)
        seen, stack = set(seeds), list(seeds)
        while stack:
            for dependent in reverse.get(stack.pop(), ()):
                if dependent not in seen:
                    seen.add(dependent)
                    stack.append(dependent)
        return seen

    def closure(self, roots: set[str]) -> set[str]:
        seen, stack = set(roots), list(roots)
        while stack:
            for ref in self.references.get(stack.pop(), ()):
                if ref not in seen:
                    seen.add(ref)
                    stack.append(ref)
        return seen


def _resolve(base_dir: str, token: str) -> str | None:
    """A repository-relative path for a relative token, cut before its first wildcard or property. None when it leaves
    the repository or names the repository root."""
    token = re.sub(r"^\$\(MSBuild(?:ThisFile|Project)Directory\)[/\\]?", "", token).replace("\\\\", "/").replace("\\", "/")
    parts = []
    for part in token.split("/"):
        if any(mark in part for mark in "*?$%@[{"):
            break
        parts.append(part)
    path = posixpath.normpath(posixpath.join(base_dir, *parts)) if parts else posixpath.normpath(base_dir)
    if path in (".", "") or path.startswith("../") or path == "..":
        return None
    return path


def _cs_claims(text: str, file_dir: str, top_level: set[str], tree: Tree) -> set[str]:
    """Repository paths a C# file builds: `Path.Combine(root, "specs", "1017-x", ...)`, a literal "studio/src/...",
    or a `../../src/x` relative to the source file. Only paths that exist in the tree count."""
    found = set()

    def longest(parts: list[str], minimum: int) -> None:
        for end in range(len(parts), minimum - 1, -1):
            candidate = "/".join(parts[:end])
            if candidate and tree.exists(candidate):
                found.add(candidate)
                return

    for match in CS_PATH_CALL.finditer(text):
        depth, index, start = 1, match.end(), match.end()
        while index < len(text) and depth:
            depth += {"(": 1, ")": -1}.get(text[index], 0)
            index += 1
        args, buf, level = [], "", 0
        for char in text[start:index - 1]:
            if char == "," and level == 0:
                args.append(buf.strip())
                buf = ""
                continue
            level += {"(": 1, ")": -1}.get(char, 0)
            buf += char
        args.append(buf.strip())
        run: list[str] = []
        for arg in args:
            literal = re.fullmatch(r'"((?:[^"\\]|\\.)*)"', arg)
            if literal:
                run += [piece for piece in literal.group(1).replace("\\\\", "/").split("/") if piece]
            elif run:
                break
        if run and run[0] in top_level:
            longest(run, 1)
    for match in CS_STRING.finditer(text):
        value = match.group(1).replace("\\\\", "/")
        if value.startswith("../"):
            resolved = _resolve(file_dir, value)
            if resolved and tree.exists(resolved) and resolved.count("/") >= 1:
                found.add(resolved)
        elif "/" in value and value.split("/", 1)[0] in top_level:
            parts = [piece for piece in value.split("/") if piece]
            longest(parts, len(parts))  # a whole literal path: a test's synthetic "src/Tasks/README.md" is no claim
    return found


def _known_test_imports(tree: Tree, projects: dict[str, str], directories: dict[str, str]) -> bool:
    """The graph does not follow ordinary imports. Decline the shortcut if they could add a source or reference."""
    imported = set()
    for path, text in (projects | directories).items():
        if MSBUILD_INDIRECT_SOURCE.search(text):
            return False
        if path == TEST_DEFAULTS:
            text = text.replace(PARENT_PROPS_IMPORT, "")
        for token in MSBUILD_IMPORT.findall(text):
            target = _resolve(posixpath.dirname(path), token)
            if target not in tree.file_set:
                return False
            if target not in directories:
                imported.add(target)
    files = tree.read_many(sorted(imported))
    for target in imported:
        text = files.get(target, "")
        if (not text.strip() or MSBUILD_PATH.search(text) or MSBUILD_SIBLING.search(text)
                or MSBUILD_INDIRECT_SOURCE.search(text) or re.search(r"<(?:Import|Compile|ProjectReference)\b", text, re.I)):
            return False
    return True


def build_graph(tree: Tree) -> Graph:
    # A failed read of any consumer can hide a link, even when the changed file and its owner are readable.
    complete = True

    def read_inputs(paths: list[str]) -> dict[str, str]:
        nonlocal complete
        texts = tree.read_many(paths)
        if any(not texts.get(path, "").strip() for path in paths):
            complete = False
        return texts

    projects = {path for path in tree.files if path.endswith(".csproj")}
    project_dirs: dict[str, list[str]] = defaultdict(list)
    for project in sorted(projects):
        project_dirs[posixpath.dirname(project)].append(project)
    top_level = {path.split("/", 1)[0] for path in tree.files}
    references: dict[str, set[str]] = {project: set() for project in projects}
    claims: list[tuple[str, str, bool]] = []
    projects_read_as_directories = set()
    holds_projects = set()
    for directory in project_dirs:
        while directory:
            holds_projects.add(directory)
            directory = posixpath.dirname(directory)

    def claim(consumer: str, path: str) -> None:
        if path in projects:
            references[consumer].add(path)
        elif path in project_dirs:
            references[consumer].update(project_dirs[path])
            if consumer not in project_dirs[path]:
                # A glob such as ../Other/*.cs becomes a reference to Other's directory, not a file claim.
                projects_read_as_directories.update(project_dirs[path])
        elif not (path + "/").startswith(posixpath.dirname(consumer) + "/"):
            claims.append((path, consumer, path not in holds_projects))

    markdown_projects = set()
    project_files = read_inputs(sorted(projects))
    for project, text in project_files.items():
        if ".md" in text:
            markdown_projects.add(project)
        base = posixpath.dirname(project)
        for token in MSBUILD_PATH.findall(text) + MSBUILD_IMPORT.findall(text):
            resolved = _resolve(base, token)
            if resolved:
                claim(project, resolved)
    msbuild_claims = list(claims)

    # Test code reaches outside its project at run time. Scan the C# under every tests/ directory, attributed to the
    # projects that compile it: the enclosing ones, and those that link it in (`<Compile Include="../Shared/*.cs" />`).
    test_projects = {project for project in projects if "/tests/" in f"/{project}"}
    test_source_owners = {}
    sources = [path for path in tree.files if path.endswith(".cs") and "/tests/" in f"/{path}"]
    for path, text in read_inputs(sources).items():
        owners = _owners(project_dirs, path)
        compilers = set(owners)
        compilers.update(consumer for prefix, consumer, _ in msbuild_claims
                         if path == prefix or path.startswith(prefix + "/"))
        # The MSBuild token scan can truncate whitespace and other special characters.
        if (len(owners) == len(compilers) == 1 and owners[0].startswith("essentials/tests/")
                and re.fullmatch(r"[a-zA-Z0-9_./-]+", path)):
            test_source_owners[path] = owners[0]
        consumers = sorted(compilers & test_projects)
        if not consumers:
            continue
        targets = _cs_claims(text, posixpath.dirname(path), top_level, tree)
        if CS_INDIRECT_SOURCE.search(text):
            complete = False
        if '@"' in text:
            # The normal C# scan skips verbatim strings. Check them for missed readers without changing other claims.
            plain = re.sub(r'@"([^"\n]*)"', lambda m: '"' + m[1].replace("\\", "/") + '"', text)
            extra = _cs_claims(plain, posixpath.dirname(path), top_level, tree) - targets
            if any(p == "essentials" or p.startswith("essentials/") for p in extra):
                complete = False
        for target in targets:
            for consumer in consumers:
                claim(consumer, target)

    shared_imports = set()
    test_lookup_root = ""
    directory_files = [path for path in tree.files if posixpath.basename(path).startswith("Directory.")]
    directories = read_inputs(directory_files)
    if TEST_DEFAULTS in tree.file_set and not directories.get(TEST_DEFAULTS, "").strip():
        shared_imports.add("essentials")  # The failed read hid the lookup itself.
    for path, text in directories.items():
        base = posixpath.dirname(path)
        # This one lookup imports a file. Scanning its arguments as paths also claims all of essentials/ and
        # essentials/tests/. Keep that conservative scope separately so no other import can be discounted.
        if (path == TEST_DEFAULTS and PARENT_PROPS_IMPORT in text
                and len(MSBUILD_IMPORT.findall(text)) == 1 and "essentials/Directory.Build.props" not in directories
                and directories.get("Directory.Build.props", "").strip()):
            text = text.replace(PARENT_PROPS_IMPORT, "")
            shared_imports.add("Directory.Build.props")
            test_lookup_root = posixpath.dirname(base)
        # Prototype roots opt out of the repository build and own their MSBuild inputs. Attribute those inputs and
        # their imports to projects in that subtree, so an explicit server reference still reaches their consumers.
        scoped = {project for project in projects if project.startswith(base + "/")} if path.startswith(PROTOTYPES) else set()
        for project in scoped:
            claims.append((path, project, True))
        for token in MSBUILD_PATH.findall(text) + MSBUILD_SIBLING.findall(text) + MSBUILD_IMPORT.findall(text):
            resolved = _resolve(base, token)
            if resolved:
                if path.startswith(PROTOTYPES):
                    for project in scoped:
                        claims.append((resolved, project, True))
                else:
                    shared_imports.add(resolved)

    # Follow imported prototype MSBuild files too. An external project importing a prototype's props must keep its
    # tests when a nested import changes; a repository-wide Directory import still selects every shard.
    pending = [(prefix, consumer) for prefix, consumer, _ in claims if prefix.startswith(PROTOTYPES)]
    pending += [(path, None) for path in shared_imports if path.startswith(PROTOTYPES)]
    visited = set()
    while pending:
        path, consumer = pending.pop()
        if (path, consumer) in visited or not path.endswith((".props", ".targets")):
            continue
        visited.add((path, consumer))
        text = tree.read(path)
        for token in MSBUILD_PATH.findall(text) + MSBUILD_SIBLING.findall(text) + MSBUILD_IMPORT.findall(text):
            resolved = _resolve(posixpath.dirname(path), token)
            if resolved:
                if consumer is None:
                    shared_imports.add(resolved)
                else:
                    claim(consumer, resolved)
                pending.append((resolved, consumer))

    solution_text = tree.read(SOLUTION) if SOLUTION in tree.file_set else ""
    solution = set(re.findall(r'Path="([^"]+\.csproj)"', solution_text))
    core: set[str] = set()
    if CORE_FILTER in tree.file_set:
        try:
            core = {p.replace("\\", "/") for p in json.loads(tree.read(CORE_FILTER))["solution"]["projects"]}
        except (ValueError, KeyError, TypeError):
            core = set()
    # The tests tree also contains support libraries and fixtures. Only a suite in the tier manifest qualifies.
    tiered = set()
    if test_lookup_root and complete and solution <= projects and _known_test_imports(tree, project_files, directories):
        try:
            manifest = json.loads(tree.read("tools/ci/test-tiers.json"))
            if manifest["schema"] == 1:
                tiered = {p["project"] for p in manifest["projects"] if p["tier"] in ("pr", "integration")}
        except (ValueError, KeyError, TypeError):
            pass
    eligible = (tiered & solution) - projects_read_as_directories
    return Graph(projects, dict(project_dirs), references, claims, shared_imports, solution, core, top_level,
                 markdown_projects, test_lookup_root,
                 {path: owner for path, owner in test_source_owners.items() if owner in eligible})


def _owners(project_dirs: dict[str, list[str]], path: str) -> list[str]:
    owners, directory = [], posixpath.dirname(path)
    while True:
        owners += project_dirs.get(directory, [])
        if not directory:
            return owners
        directory = posixpath.dirname(directory)


@dataclass
class Decision:
    everything: bool
    reason: str
    changed_projects: set[str] = field(default_factory=set)
    affected: set[str] = field(default_factory=set)
    placed_elsewhere: list[str] = field(default_factory=list)
    unbuilt: set[str] = field(default_factory=set)
    known: set[str] = field(default_factory=set)

    def keeps(self, project: str) -> bool:
        """Whether a test project runs. A project the graph does not know is kept: it cannot be proven unaffected."""
        return self.everything or project in self.affected or project not in self.known


def shared_input(path: str, graph: Graph | None = None, *, single_test_owner: bool = False) -> str | None:
    """Why this path selects everything on its own, or None."""
    name = posixpath.basename(path)
    if graph is not None and any(path == prefix or path.startswith(prefix + "/") for prefix in graph.shared_imports):
        # A wildcard import is resolved to its stable directory prefix; every matching descendant remains shared.
        return "imported by a shared Directory.* file"
    if graph and graph.test_lookup_root and not single_test_owner and path.startswith(graph.test_lookup_root + "/"):
        return "under the shared test defaults lookup"
    if path.startswith(PROTOTYPES):
        # Other prototype-local build inputs are scoped to their consumers, rather than every server shard.
        return None
    if path.startswith(SHARED_PREFIXES) or path in SHARED_FILES:
        return "CI, map or build tooling"
    if name.startswith("Directory.") and name.endswith((".props", ".targets", ".rsp")):
        return "a shared MSBuild file"
    if name.lower() in SHARED_NAMES and (name != "packages.lock.json" or graph is None or not graph.owners(path)):
        return "a shared build input"
    if name.endswith(SHARED_SUFFIXES):
        return "a solution or analyzer file"
    return None


def read_only_by_always_run_jobs(path: str) -> bool:
    """A path outside every project that only jobs which run on every non-documentation pull request read, so no shard
    has to run for it. A test that reads one by path is still selected through the scan.

    - Markdown. change_scope keeps a module README or the root EXTENSION_POINTS.md out of the documentation fast path
      because the catalog link guards read them; they run in Architecture guards and in Plan tiers
      (check-catalog-links.py), and the extension-point map in Generated maps fresh.
    - A spec contract (specs/*/contracts/**). change_scope keeps them out of the fast path for
      ManagementApiOperationInventoryTests, which is in Architecture guards.
    - A committed solution filter (.slnf). PR shards derive their build from Elsa.Server.slnx. Core-only builds
      Elsa.Server.Core.slnf, and Generated maps fresh regenerates and compares every filter."""
    return path.endswith((".md", ".slnf")) or change_scope._matches(path, CONTRACTS)


def decide(paths: list[str], graph: Graph, always_run: set[str] = frozenset()) -> Decision:
    """`always_run` are test projects with their own job (Architecture guards); their build closure always builds."""
    if not paths:
        return Decision(True, "the diff is empty or could not be read")
    # Only a whole range of existing sources in one test project can skip the lookup's directory prefix.
    test_owners = {graph.test_source_owners.get(path) for path in paths}
    single_test_owner = len(test_owners) == 1 and None not in test_owners
    changed: set[str] = set()
    placed = []
    for path in paths:
        why = shared_input(path, graph, single_test_owner=single_test_owner)
        if why:
            return Decision(True, f"`{path}` is {why}")
        if path.endswith(".csproj") and path not in graph.projects and not path.startswith(PROTOTYPES):
            return Decision(True, f"`{path}` is a project this change deletes")
        owners = graph.owners(path)
        if path.startswith(PROTOTYPES) and posixpath.basename(path).startswith("Directory.") \
                and path.endswith((".props", ".targets", ".rsp")):
            # Implicit MSBuild inputs own their subtree even when this change deletes the file, so the head graph
            # can still follow a server project's reference to one of the prototype projects below it.
            prefix = posixpath.dirname(path) + "/"
            owners += [project for project in graph.projects if project.startswith(prefix)]
        if path.endswith(".md"):
            owners = [owner for owner in owners if owner in graph.markdown_projects]
        shared = next((owner for owner in owners if owner in graph.shared_imports), None)
        if shared:
            return Decision(True, f"`{path}` belongs to `{shared}`, which a Directory.* file gives every project")
        consumers, placed_by_claim = graph.claimants(path)
        # A specific outside reader still forces everything. Keep broad tree readers in the normal traversal.
        if single_test_owner and placed_by_claim:
            return Decision(True, f"`{path}` is read from outside its test project")
        changed.update(owners)
        changed.update(consumers)
        if consumers and not owners:
            placed.append(path)
        if owners or placed_by_claim:
            continue
        if path.startswith((*SEPARATE_TREES, PROTOTYPES)) or read_only_by_always_run_jobs(path):
            continue
        if change_scope.first_full_run_path([path]) is None:
            continue  # documentation no project reads
        return Decision(True, f"`{path}` is outside every project and is not documentation")
    affected = graph.dependents(changed)
    built = graph.closure(set(always_run) | graph.always_built)
    unbuilt = (affected & graph.solution) - built
    return Decision(False, "affected projects only", changed, affected, placed, unbuilt, set(graph.projects))


def changed_paths(base: str, head: str) -> list[str]:
    return change_scope.changed_paths(base, head)


def compute(base: str | None, head: str | None, tree: Tree | None = None,
            always_run: set[str] = frozenset()) -> Decision:
    """The decision for a pull request's range; any failure reads as select-everything."""
    if not base or not head:
        return Decision(True, "no base to diff against")
    try:
        paths = changed_paths(base, head)
        graph = build_graph(tree or Tree.worktree())
    except (subprocess.CalledProcessError, OSError, ValueError) as error:
        return Decision(True, f"the diff or the project graph could not be read ({error})")
    return decide(paths, graph, always_run)


# Self-test -----------------------------------------------------------------------------------------------------------

def _tree(files: dict[str, str]) -> Tree:
    return Tree(sorted(files), lambda paths: {path: files.get(path, "") for path in paths})


def _csproj(*refs: str, extra: str = "") -> str:
    items = "".join(f'<ProjectReference Include="{ref}" />' for ref in refs)
    return f'<Project Sdk="Microsoft.NET.Sdk"><ItemGroup>{items}{extra}</ItemGroup></Project>'


def fixture_tree() -> Tree:
    return _tree({
        "Directory.Build.props": ('<Project><Import Project="$(MSBuildThisFileDirectory)VersionLines.props" />'
                                  '<PropertyGroup><A>$(MSBuildThisFileDirectory)build/Analyzer/Analyzer.csproj</A>'
                                  '</PropertyGroup></Project>'),
        "build/Analyzer/Analyzer.csproj": _csproj(),
        "build/Analyzer/Rule.cs": "",
        "VersionLines.props": "<Project />",
        "Elsa.Server.slnx": "".join(f'<Project Path="{p}" />' for p in (
            "src/Core/Core.csproj", "src/Leaf/Leaf.csproj", "src/Mid/Mid.csproj", "src/Orphan/Orphan.csproj",
            "tests/Core/Core.Tests.csproj", "tests/Leaf/Leaf.Tests.csproj", "tests/Mid/Mid.Tests.csproj",
            "tests/Arch/Arch.Tests.csproj", "server/apps/Host/Host.csproj")),
        "Elsa.Server.Core.slnf": json.dumps({"solution": {"projects": ["src\\Core\\Core.csproj"]}}),
        "src/Core/Core.csproj": _csproj(),
        "src/Core/Thing.cs": "",
        "src/Leaf/Leaf.csproj": _csproj("../Core/Core.csproj"),
        "src/Leaf/Leaf.cs": "",
        "src/Leaf/EXTENSION_POINTS.md": "",
        "src/Mid/README.md": "",
        "src/Mid/Mid.csproj": _csproj("..\\Core\\Core.csproj", extra='<None Include="README.md" Pack="true" />'),
        "src/Mid/Mid.cs": "",
        "src/Orphan/Orphan.csproj": _csproj(),
        "src/Orphan/Orphan.cs": "",
        "server/apps/Shared.targets": "<Project />",
        "server/apps/Host/Host.csproj": _csproj("../../../src/Mid/Mid.csproj", extra=(
            '<Compile Include="../../../e2e/Probe.cs" />'
            '<Import Project="$(MSBuildThisFileDirectory)../Shared.targets" />')),
        "e2e/Probe.cs": "",
        "e2e/run.ps1": "",
        "tests/Core/Core.Tests.csproj": _csproj("../../src/Core/Core.csproj"),
        "tests/Leaf/Leaf.Tests.csproj": _csproj("../../src/Leaf/Leaf.csproj", extra=(
            '<None Include="../../specs/9-x/evidence/*.json" CopyToOutputDirectory="PreserveNewest" />')),
        "tests/Mid/Mid.Tests.csproj": _csproj("../../src/Mid/Mid.csproj"),
        "tests/Mid/Reads.cs": 'var p = Path.Combine(root, "studio", "src", "fixture.json");',
        "tests/Host/Host.Tests.csproj": _csproj(extra=(
            '<PropertyGroup><HostProject>$([System.IO.Path]::GetFullPath(\'$(MSBuildProjectDirectory)/'
            '../../server/apps/Host/Host.csproj\'))</HostProject></PropertyGroup>')),
        "tests/Arch/Arch.Tests.csproj": _csproj("../../src/Core/Core.csproj"),
        "tests/Etl/Etl.Tests.csproj": _csproj(extra='<Compile Include="../Shared/*.cs" />'),
        "tests/Shared/Reader.cs": 'var db = Path.Combine(FindRoot(),\n    "fixtures", "etl", "v1.db");',
        "tests/Shared/Fixtures/runtime.db": "",
        "fixtures/etl/v1.db": "",
        "specs/9-x/evidence/a.json": "",
        "specs/9-x/spec.md": "",
        "docs/guide.md": "",
        "studio/src/fixture.json": "",
        "studio/src/Studio.Core/Studio.Core.csproj": _csproj(),
        "studio/src/Studio.Core/Page.razor": "",
        "studio/package.json": "",
        "studio/Directory.Build.props": "<Project />",
        "tools/ci/test-tiers.json": "{}",
        "tools/bpmn/restore_evidence.py": "",
        "README.md": "",
        "website/index.html": "",
        "EXTENSION_POINTS.md": "",
        "src/README.md": "",
        "tools/studio/Probe/browser.mjs": "",
        "prototypes/kernel/Directory.Build.props": '<Project><Import Project="$(MSBuildThisFileDirectory)Version.props" /></Project>',
        "prototypes/kernel/Directory.Packages.props": "<Project />",
        "prototypes/kernel/Version.props": "<Project />",
        "prototypes/kernel/sim/Sim.csproj": _csproj(),
        "prototypes/kernel/sim/World.cs": "",
        "prototypes/kernel/run.sh": "",
        "prototypes/kernel/Shared.targets": "<Project />",
        "prototypes/kernel/Nested.props": '<Project><Import Project="$(MSBuildThisFileDirectory)Version.props" /></Project>',
        "prototypes/other/Other.csproj": _csproj(),
        "tests/Prototype/Prototype.Tests.csproj": _csproj("../../prototypes/kernel/sim/Sim.csproj"),
        "tests/Import/Import.Tests.csproj": _csproj(extra='<Import Project="../../prototypes/kernel/Shared.targets" />'),
        "tests/Nested/Nested.Tests.csproj": _csproj(extra='<Import Project="../../prototypes/kernel/Nested.props" />'),
    })


def self_test() -> int:
    failures: list[str] = []

    def check(name: str, condition: bool) -> None:
        if not condition:
            failures.append(name)

    graph = build_graph(fixture_tree())
    arch = {"tests/Arch/Arch.Tests.csproj"}

    def run(*paths: str) -> Decision:
        return decide(list(paths), graph, arch)

    d = run("src/Leaf/Leaf.cs")
    check("leaf: only its dependents", not d.everything and d.affected == {"src/Leaf/Leaf.csproj", "tests/Leaf/Leaf.Tests.csproj"})
    d = run("src/Core/Thing.cs")
    check("core: every dependent, backslash references included",
          not d.everything and {"tests/Core/Core.Tests.csproj", "tests/Leaf/Leaf.Tests.csproj", "tests/Mid/Mid.Tests.csproj",
                                "tests/Host/Host.Tests.csproj", "server/apps/Host/Host.csproj"} <= d.affected)
    d = run("src/Mid/Mid.cs")
    check("a path property to a project is a reference", "tests/Host/Host.Tests.csproj" in d.affected)
    d = run("specs/9-x/evidence/a.json", "src/Leaf/Leaf.cs")
    check("glob evidence maps to its consumer", not d.everything and "tests/Leaf/Leaf.Tests.csproj" in d.affected)
    d = run("e2e/Probe.cs")
    check("a linked Compile item is placed in its consumer", not d.everything and "server/apps/Host/Host.csproj" in d.affected
          and "tests/Host/Host.Tests.csproj" in d.affected)
    d = run("server/apps/Shared.targets")
    check("an imported .targets maps to its importer", not d.everything and "server/apps/Host/Host.csproj" in d.affected)
    d = run("studio/src/fixture.json")
    check("a C# Path.Combine reader is a consumer", not d.everything and "tests/Mid/Mid.Tests.csproj" in d.affected)
    d = run("studio/package.json", "studio/src/Studio.Core/Page.razor")
    check("the Studio tree selects no server test", not d.everything and not (d.affected & {
        "tests/Core/Core.Tests.csproj", "tests/Leaf/Leaf.Tests.csproj", "tests/Mid/Mid.Tests.csproj"}))
    for path in ("Directory.Build.props", "VersionLines.props", "studio/Directory.Build.props", "global.json",
                 "NuGet.config", "Elsa.Server.slnx", "tools/ci/test-tiers.json",
                 ".github/workflows/ci.yml", "tools/maps/x.cs", "tools/bpmn/restore_evidence.py", "packages.lock.json",
                 ".editorconfig"):
        check(f"shared input selects everything: {path}", run(path, "src/Leaf/Leaf.cs").everything)
    check("a project every project gets from Directory.Build.props selects everything",
          run("build/Analyzer/Rule.cs").everything)
    check("a lock file inside a project is that project's",
          not run("src/Leaf/packages.lock.json").everything)
    check("outside every project selects everything", run("e2e/run.ps1").everything)
    check("an unlisted root file selects everything", run("website/index.html").everything)
    check("a deleted project selects everything", run("src/Gone/Gone.csproj").everything)
    check("an empty diff selects everything", run().everything)
    d = run("docs/guide.md", "README.md", "specs/9-x/spec.md")
    check("documentation alone selects no project", not d.everything and not d.affected)
    d = run("EXTENSION_POINTS.md", "src/README.md", "src/Leaf/Leaf.cs")
    check("Markdown only the always-run guards read selects no extra project",
          not d.everything and d.affected == {"src/Leaf/Leaf.csproj", "tests/Leaf/Leaf.Tests.csproj"})
    d = run("tests/Shared/Fixtures/runtime.db")
    check("a file under a linked source directory is placed in the project that links it",
          not d.everything and d.affected == {"tests/Etl/Etl.Tests.csproj"})
    d = run("fixtures/etl/v1.db")
    check("a path that linked-in C# reads is placed in the project that links it",
          not d.everything and d.affected == {"tests/Etl/Etl.Tests.csproj"})
    d = run("specs/9-x/contracts/api.yaml", "src/Leaf/Leaf.cs")
    check("a spec contract selects no extra shard", not d.everything and d.affected == {
        "src/Leaf/Leaf.csproj", "tests/Leaf/Leaf.Tests.csproj"})
    d = run("Elsa.Server.Core.slnf", "src/Leaf/Leaf.cs")
    check("a solution filter selects no extra shard", not d.everything and d.affected == {
        "src/Leaf/Leaf.csproj", "tests/Leaf/Leaf.Tests.csproj"})
    d = run("src/Leaf/EXTENSION_POINTS.md")
    check("Markdown a project does not name is not that project's input", not d.everything and not d.affected)
    d = run("src/Mid/README.md")
    check("Markdown a project packs is that project's input", "src/Mid/Mid.csproj" in d.changed_projects)
    d = run("tools/studio/Probe/browser.mjs")
    check("a tools/studio probe selects no server test", not d.everything and not d.affected)
    d = run("src/Orphan/Orphan.cs")
    check("an untested solution project needs the solution build", d.unbuilt == {"src/Orphan/Orphan.csproj"})
    check("an always-built project alone is built", "src/Core/Core.csproj" not in run("src/Core/Thing.cs").unbuilt)

    defaults = "essentials/tests/Directory.Build.props"
    lookup = """<Import Project="$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))" />"""
    suite, reader = "essentials/tests/A/A.csproj", "essentials/tests/B/B.csproj"
    first, second = "essentials/tests/A/One.cs", "essentials/tests/A/Cases/Two.cs"
    dependent = "tests/Consumer/Consumer.csproj"
    tier_file = "tools/ci/test-tiers.json"
    files = {
        "Directory.Build.props": "<Project />", defaults: f"<Project>{lookup}</Project>",
        SOLUTION: "".join(f'<Project Path="{p}" />' for p in (suite, reader, dependent)),
        tier_file: json.dumps({"schema": 1, "projects": [{"project": p, "tier": "pr"} for p in (suite, reader)]}),
        suite: _csproj(), first: "class One {}", second: "class Two {}",
        reader: _csproj(), "essentials/tests/B/Reader.cs": 'Path.Combine(root, "essentials", "tests");',
        dependent: _csproj("../../essentials/tests/A/A.csproj"),
        "essentials/tests/Support/Support.csproj": _csproj(), "essentials/tests/Support/Helper.cs": "class Helper {}",
        "essentials/src/App/App.csproj": _csproj(), "essentials/src/App/App.cs": "class App {}",
    }
    test_graph = build_graph(_tree(files))
    for paths in ([first], [first, second]):
        d = decide(paths, test_graph, {reader})
        check(f"parent props lookup keeps the test owner, broad readers and reverse references: {paths}",
              not d.everything and d.changed_projects == {suite, reader} and d.affected == {suite, reader, dependent}
              and d.unbuilt == {suite, dependent})
    for paths in ([first, "README.md"], [first, "essentials/tests/B/Reader.cs"], ["essentials/src/App/App.cs"],
                  ["essentials/tests/Support/Helper.cs"], ["essentials/tests/A/Gone.cs"], [suite], [defaults],
                  ["Directory.Build.props"], [first, "tools/ci/affected_tests.py"]):
        check(f"parent props lookup remains conservative: {paths}", decide(paths, test_graph).everything)
    for name, overrides in (
        ("an unresolved lookup", {"Directory.Build.props": ""}),
        ("a nearer defaults file", {"essentials/Directory.Build.props": "<Project />"}),
        ("unknown lookup arguments", {defaults: lookup.replace("Directory.Build.props", "$(File)")}),
        ("an additional import", {defaults: f'<Project>{lookup}<Import Project="$(Unknown)" /></Project>'}),
        ("a second owner", {"essentials/tests/A/Other.csproj": _csproj()}),
        ("an unreadable source", {first: ""}),
        ("an unreadable project", {suite: ""}),
        ("an unreadable outside project", {reader: ""}),
        ("an unreadable outside test", {"essentials/tests/B/Reader.cs": ""}),
        ("unreadable test defaults", {defaults: ""}),
        ("an unreadable shared build file", {"Directory.Build.targets": ""}),
        ("an unresolved project import", {reader: _csproj(extra='<Import Project="Missing.props" />')}),
        ("a linked source in imported props", {reader: _csproj(extra='<Import Project="Links.props" />'),
                                               "essentials/tests/B/Links.props": _csproj(extra='<Compile Include="../A/One.cs" />')}),
        ("a linked source in nested targets", {reader: _csproj(extra='<Import Project="Links.props" />'),
                                              "essentials/tests/B/Links.props": '<Project><Import Project="Nested.targets" /></Project>',
                                              "essentials/tests/B/Nested.targets": _csproj(extra='<Compile Include="../A/One.cs" />')}),
        ("an unreadable manifest", {tier_file: "{"}),
        ("a linked file", {reader: _csproj(extra='<Compile Include="../A/One.cs" />')}),
        ("a linked directory", {reader: _csproj(extra='<Compile Include="../A/*.cs" />')}),
        ("a property-rooted link", {reader: _csproj(extra='<Compile Include="$(Sibling)/A/One.cs" />')}),
        ("a property-rooted glob", {reader: _csproj(extra=r'<Content Include="$(Sibling)\A\**\*" />')}),
        ("a repository-rooted link", {reader: _csproj(extra=f'<None Include="$(_ElsaRepositoryRoot){first}" />')}),
        ("a shared property-rooted link", {"Directory.Build.props": _csproj(extra='<AdditionalFiles Include="$(Tests)/A/One.cs" />')}),
        ("a runtime file reader", {"essentials/tests/B/Reader.cs": f'File.ReadAllText("{first}");'}),
        ("a verbatim path", {"essentials/tests/B/Reader.cs": f'File.ReadAllText(@"{first}");'}),
        ("a verbatim Path.Combine argument", {"essentials/tests/B/Reader.cs": f'Path.Combine(root, @"{first}");'}),
        ("a verbatim Windows path", {"essentials/tests/B/Reader.cs": r'File.ReadAllText(@"essentials\tests\A\One.cs");'}),
        ("a relative verbatim Windows path", {"essentials/tests/B/Reader.cs": r'File.ReadAllText(@"..\A\One.cs");'}),
        ("an interpolated repository path", {"essentials/tests/B/Reader.cs": f'File.ReadAllText($"{{root}}/{first}");'}),
        ("an interpolated directory", {"essentials/tests/B/Reader.cs": r'Path.Combine($@"{root}\essentials\tests", "A", "One.cs");'}),
        ("an interpolated source path", {"essentials/tests/B/Reader.cs": 'File.ReadAllText($"{tests}/A/One.cs");'}),
        ("an interpolated source name", {"essentials/tests/B/Reader.cs": 'File.ReadAllText($"essentials/tests/A/{name}.cs");'}),
        ("a separate shared wildcard", {"Directory.Build.props": '<Project><Import Project="essentials/tests/*.cs" /></Project>'}),
    ):
        check(f"parent props lookup stays broad for {name}", decide([first], build_graph(_tree(files | overrides))).everything)
    for importer, prefix in ((reader, "../../../"), ("Directory.Build.props", "")):
        for item, root in (("Content", "$(MSBuildThisFileDirectory)"), ("None", "$(_ElsaRepositoryRoot)")):
            copied = _csproj(extra=f'<{item} Include="{root}{first}" CopyToOutputDirectory="Always" />')
            imported = {importer: f'<Project><Import Project="{prefix}Links.props" /></Project>', "Links.props": copied}
            check(f"an imported {item} from {importer} keeps every reader",
                  decide([first], build_graph(_tree(files | imported))).everything)
    spaced = "essentials/tests/A/One Test.cs"
    for outside in ({reader: _csproj(extra='<Compile Include="../A/One Test.cs" />')},
                    {"Directory.Build.props": f'<Project><Compile Include="$(MSBuildThisFileDirectory){spaced}" /></Project>'}):
        check("a source path with spaces can be truncated by the import scan",
              decide([spaced], build_graph(_tree(files | {spaced: "class Test {}"} | outside))).everything)
    missing = Tree(sorted(files), lambda paths: {p: files[p] for p in paths if p != dependent})
    check("a missing consumer graph read keeps the full run", decide([first], build_graph(missing)).everything)

    d = run("prototypes/kernel/run.sh", "prototypes/kernel/Notes.txt")
    check("isolated prototype scripts select no server shard", not d.everything and not d.affected)
    d = run("prototypes/kernel/sim/World.cs")
    check("a real reference to a prototype still selects its consumer", not d.everything and d.affected == {
        "prototypes/kernel/sim/Sim.csproj", "tests/Prototype/Prototype.Tests.csproj"})
    d = run("prototypes/kernel/Shared.targets")
    check("an explicit prototype import still selects its consumer", not d.everything and
          d.affected == {"tests/Import/Import.Tests.csproj"})
    for path in ("prototypes/kernel/Directory.Build.props", "prototypes/kernel/Version.props"):
        d = run(path)
        expected = {"prototypes/kernel/sim/Sim.csproj", "tests/Prototype/Prototype.Tests.csproj"}
        if path.endswith("Version.props"):
            expected.add("tests/Nested/Nested.Tests.csproj")
        check(f"prototype build inputs select their own consumers: {path}", not d.everything and d.affected == expected)
    for path in ("prototypes/kernel/global.json", "prototypes/kernel/NuGet.config", "prototypes/kernel/Kernel.slnx"):
        check(f"prototype-local configuration does not select every shard: {path}", not run(path).everything)
    d = run("prototypes/kernel/run.sh", "src/Leaf/Leaf.cs")
    check("mixed prototype and server changes retain the server selection", not d.everything and d.affected == {
        "src/Leaf/Leaf.csproj", "tests/Leaf/Leaf.Tests.csproj"})
    check("a shared root input with prototypes still selects everything",
          run("Directory.Build.props", "prototypes/kernel/run.sh").everything)
    shared_files = {path: fixture_tree().read(path) for path in fixture_tree().files}
    shared_files["Directory.Build.props"] = '<Project><Import Project="$(MSBuildThisFileDirectory)prototypes/kernel/Version.props" /></Project>'
    check("a prototype file imported by the shared root still selects everything",
          decide(["prototypes/kernel/Version.props"], build_graph(_tree(shared_files)), arch).everything)
    shared_files["Directory.Build.props"] = '<Project><Import Project="prototypes/kernel/Version.props" /></Project>'
    check("a literal prototype import from the shared root still selects everything",
          decide(["prototypes/kernel/Version.props"], build_graph(_tree(shared_files)), arch).everything)
    shared_files["prototypes/kernel/Nested.props"] = '<Project><Import Project="Version.props" /></Project>'
    literal_graph = build_graph(_tree(shared_files | {"Directory.Build.props": "<Project />"}))
    d = decide(["prototypes/kernel/Version.props"], literal_graph, arch)
    check("a literal nested import retains the explicit external consumer",
          not d.everything and "tests/Nested/Nested.Tests.csproj" in d.affected)
    shared_files["Directory.Build.props"] = '<Project><Import Project="prototypes/kernel/*.props" /></Project>'
    check("a shared wildcard prototype import selects everything under its prefix",
          decide(["prototypes/kernel/Version.props"], build_graph(_tree(shared_files)), arch).everything)
    check("a shared wildcard does not claim a sibling prototype root",
          not decide(["prototypes/other/Notes.txt"], build_graph(_tree(shared_files)), arch).everything)
    shared_files["Directory.Build.props"] = '<Project><Import Project="prototypes/kernel/Nested.props" /></Project>'
    shared_files["prototypes/kernel/Nested.props"] = '<Project><Import Project="*.props" /></Project>'
    check("a nested shared wildcard prototype import selects everything under its prefix",
          decide(["prototypes/kernel/Version.props"], build_graph(_tree(shared_files)), arch).everything)
    shared_files["prototypes/kernel/Nested.props"] = '<Project><Import Project="Version.props" /></Project>'
    shared_files["Directory.Build.props"] = '<Project><Import Project="$(MSBuildThisFileDirectory)prototypes/kernel/Nested.props" /></Project>'
    check("a nested prototype import from the shared root still selects everything",
          decide(["prototypes/kernel/Version.props"], build_graph(_tree(shared_files)), arch).everything)
    del shared_files["prototypes/kernel/Version.props"]
    check("a deleted nested shared prototype import still selects everything",
          decide(["prototypes/kernel/Version.props"], build_graph(_tree(shared_files)), arch).everything)
    shared_files["Directory.Build.props"] = '<Project><Import Project="$(MSBuildThisFileDirectory)prototypes/kernel/Version.props" /></Project>'
    check("a deleted direct shared prototype import still selects everything",
          decide(["prototypes/kernel/Version.props"], build_graph(_tree(shared_files)), arch).everything)
    del shared_files["prototypes/kernel/sim/Sim.csproj"]
    shared_files["Directory.Build.props"] = "<Project />"
    d = decide(["prototypes/kernel/sim/Sim.csproj"], build_graph(_tree(shared_files)), arch)
    check("deleting a prototype project retains explicit consumers without selecting everything",
          not d.everything and d.affected == {"tests/Prototype/Prototype.Tests.csproj"})
    for filename in ("Directory.Build.props", "Directory.Packages.props"):
        files = {path: fixture_tree().read(path) for path in fixture_tree().files}
        files.pop(f"prototypes/kernel/{filename}", None)
        d = decide([f"prototypes/kernel/{filename}"], build_graph(_tree(files)), arch)
        check(f"a deleted implicit prototype build input retains referenced consumers: {filename}",
              not d.everything and "tests/Prototype/Prototype.Tests.csproj" in d.affected)

    with tempfile.TemporaryDirectory() as repository:
        subprocess.run(["git", "-C", repository, "init", "--quiet"], check=True)
        for name, text in (("tracked.cs", ""), ("New.Tests.csproj", _csproj()), (".gitignore", "ignored.txt\n"),
                           ("ignored.txt", "")):
            with open(os.path.join(repository, name), "w", encoding="utf-8") as handle:
                handle.write(text)
        subprocess.run(["git", "-C", repository, "add", "tracked.cs", ".gitignore"], check=True)
        check("the working tree lists tracked files only by default",
              Tree.worktree(repository).files == [".gitignore", "tracked.cs"])
        local = Tree.worktree(repository, include_untracked=True)
        check("a local run also sees untracked files, never ignored ones",
              local.files == [".gitignore", "New.Tests.csproj", "tracked.cs"])
        check("an untracked project is part of the local graph", "New.Tests.csproj" in build_graph(local).projects)
        os.remove(os.path.join(repository, "tracked.cs"))
        check("a file deleted without git rm is gone from the local tree, and still listed for CI's tracked view",
              "tracked.cs" not in Tree.worktree(repository, include_untracked=True).files
              and "tracked.cs" in Tree.worktree(repository).files)

    for failure in failures:
        print(f"affected_tests self-test: {failure}", file=sys.stderr)
    if failures:
        return 1
    print("affected_tests self-test: all cases pass")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--base")
    parser.add_argument("--head")
    parser.add_argument("--rev", help="read the project graph from this revision instead of the working tree")
    args = parser.parse_args()
    if args.self_test:
        return self_test()
    tree = Tree.revision(args.rev) if args.rev else None
    decision = compute(args.base, args.head, tree)
    print(json.dumps({"everything": decision.everything, "reason": decision.reason,
                      "changed": sorted(decision.changed_projects), "affected": sorted(decision.affected),
                      "unbuilt": sorted(decision.unbuilt)}, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
