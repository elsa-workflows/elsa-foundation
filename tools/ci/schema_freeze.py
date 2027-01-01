#!/usr/bin/env python3
"""Require a provider-specific change note before the 4.0 cutoff and freeze the schema afterwards.

ModuleMigrationTests checks that each model matches its single Initial migration. Compare what migrations do
to a database here, so a module can still move or a context get another name.
"""

from __future__ import annotations

import argparse
from collections import defaultdict
from itertools import combinations
from pathlib import PurePosixPath
import re
import sys
from typing import Optional

from new_mess import blobs, read_blobs
from stored_data import IMPACT_HEADING, change_notes, section

# Set this to True before the first supported database or the release candidate, whichever comes first.
FROZEN = False
NOTES = "foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests/StoredData/Changes/"

MIGRATION = re.compile(r"/src/(?:.+/)?Migrations/.+\.cs$")
NAMES = re.compile(
    r"^\s*(?:using [\w.]+;|namespace [\w.]+;?|\[DbContext\(typeof\(\w+\)\)\]|(?:public )?partial class \w+(?: : \w+)?)[ \r]*\n",
    re.MULTILINE)
# Preview packages that no released database contains yet, so their tables may still change.
PREVIEW_MODULES = ("modules/PacedCalls/",)


def is_migration(path: str) -> bool:
    return bool(MIGRATION.search(path)) and "/tests/" not in path and not path.startswith(PREVIEW_MODULES)


def migration_folders(files: dict[str, str]) -> dict[str, dict[str, str]]:
    folders = defaultdict(dict)
    for path, text in files.items():
        if is_migration(path):
            folder, name = path.rsplit("/", 1)
            folders[folder][name] = text
    return dict(folders)


def folder_signature(files: dict[str, str]) -> tuple[tuple[str, str], ...]:
    """The operations, designer and snapshot must move together, even if a context changes name."""
    def role(name: str) -> str:
        if name.endswith("ModelSnapshot.cs"):
            return "snapshot"
        return "designer" if name.endswith(".Designer.cs") else "migration"

    return tuple(sorted((role(name), text) for name, text in files.items()))


Owner = tuple[Optional[PurePosixPath], Optional[str]]


def migration_owners(folders: dict[str, dict[str, str]], tree: dict[str, str]) -> dict[str, Owner]:
    """Associate each generated designer with its containing project and context."""
    projects = {PurePosixPath(path).parent for path in tree if path.endswith(".csproj")}
    owners = {}
    for folder, files in folders.items():
        directory = PurePosixPath(folder)
        project = next((path for path in (directory, *directory.parents) if path in projects), None)
        context = next((context_name(text) for name, text in files.items() if name.endswith(".Designer.cs")), None)
        owners[folder] = (project, context)
    return owners


def schema_delta(original: dict[str, dict[str, str]], remaining: dict[str, dict[str, str]],
                 before: dict[str, Owner], after: dict[str, Owner]) -> tuple[list[str], set[str]]:
    """Match whole moves one to one, then report changed files and providers left without a replacement."""
    def normalized(folders):
        return {folder: {name: NAMES.sub("", text) for name, text in contents.items()}
                for folder, contents in folders.items()}

    old, new = normalized(original), normalized(remaining)
    old_owners, new_owners = dict(before), dict(after)

    def index(owners, location, use_name):
        grouped = defaultdict(list)
        for folder, (project, name) in owners.items():
            path = PurePosixPath(folder)
            # Modules use Migrations/<Context>/<Provider>. OpenIddict uses <Provider>/Migrations.
            provider = path.parent.name if path.name == "Migrations" else path.name
            grouped[provider, location(folder, project), name if use_name else None].append(folder)
        return grouped

    # Prefer the same context. For a rename, use the location alone. Split up ambiguous moves.
    locations = (lambda folder, project: project,
                 lambda folder, project: folder,
                 lambda folder, project: folder.partition("/src/")[0],
                 lambda folder, project: None)
    for use_name in (True, False):
        for location in locations:
            sources = index(old_owners, location, use_name)
            destinations = index(new_owners, location, use_name)
            for shared in sources.keys() & destinations.keys():
                if len(sources[shared]) != 1 or len(destinations[shared]) != 1:
                    continue
                source, target = sources[shared][0], destinations[shared][0]
                # Reserve a changed pair too. Another project's Initial cannot replace it.
                del old_owners[source], new_owners[target]
                if folder_signature(old[source]) == folder_signature(new[target]):
                    del old[source], new[target]

    changed = []
    for folder in old.keys() | new.keys():
        left, right = old.get(folder, {}), new.get(folder, {})
        changed.extend(f"{folder}/{name}" for name in left.keys() | right.keys()
                       if left.get(name) != right.get(name) or left == right)
    return sorted(changed), old.keys() - new.keys()


def migration_ids(text: str) -> list[str]:
    """The designer attribute determines the ID applied by EF, even after a file rename."""
    return re.findall(r'^\s*\[Migration\("([^"]+)"\)\]\s*$', text, re.MULTILINE)


def context_name(text: str) -> str | None:
    """Read the generated EF attribute, keeping explicit namespace qualification."""
    contexts = re.findall(r"^\s*\[DbContext\(typeof\(\s*(?:global::)?([\w.]+)\s*\)\)\]\s*$", text, re.MULTILINE)
    return contexts[0] if len(contexts) == 1 else None


def same_context(left: str, right: str) -> bool:
    if "." in left and "." in right:
        return left == right
    return left.rsplit(".", 1)[-1] == right.rsplit(".", 1)[-1]


def initial_id(files: dict[str, str]) -> str | None:
    """Check the final folder, including unchanged files and providers outside the module catalog."""
    snapshots = [name for name in files if name.endswith("ModelSnapshot.cs")]
    designers = [name for name in files if name.endswith(".Designer.cs")]
    if len(files) != 3 or len(snapshots) != 1 or len(designers) != 1:
        return None
    context = context_name(files[designers[0]])
    snapshot_context = context_name(files[snapshots[0]])
    if not context or not snapshot_context or not same_context(context, snapshot_context):
        return None
    migration = designers[0].removesuffix(".Designer.cs")
    if not re.fullmatch(r"[0-9]{14}_Initial", migration) or migration + ".cs" not in files:
        return None
    # Expect a single scaffolded attribute. A second declaration can share a file or carry a comment.
    declarations = sum(len(re.findall(r"\bMigration(?:Attribute)?\s*\(", text)) for text in files.values())
    return migration if declarations == 1 and migration_ids(files[designers[0]]) == [migration] else None


def duplicate_contexts(owners: dict[str, Owner]) -> set[str]:
    """Include contexts outside the module catalog. EF discovers migrations by context within an assembly."""
    by_project = defaultdict(list)
    for folder, (project, context) in owners.items():
        if context:
            by_project[project].append((folder, context))

    duplicates = set()
    for contexts in by_project.values():
        for (first, left), (second, right) in combinations(contexts, 2):
            if same_context(left, right):
                duplicates.update((first, second))
    return duplicates


def find_changes(base: dict[str, str], head: dict[str, str], *, frozen: bool) -> list[tuple[str, str]]:
    original, remaining = migration_folders(base), migration_folders(head)
    owners = migration_owners(remaining, head)
    changes, removed = schema_delta(original, remaining, migration_owners(original, base), owners)
    duplicates = duplicate_contexts(owners)
    problems = [(folder, "Keep one Initial per context in each project. See tools/ef/README.md.")
                for folder in sorted(duplicates)]
    problems.extend((folder, "Keep migrations under their owning project. See tools/ef/README.md.")
                    for folder, (project, _) in sorted(owners.items()) if project is None)
    if frozen and changes:
        return problems + [(path, "The 4.0 schema is frozen. See tools/ef/README.md.") for path in changes]

    affected = {path.rsplit("/", 1)[0] for path in changes}
    # Include the source of a move even if its designer is unchanged.
    previous = {identifier for folder in affected for text in original.get(folder, {}).values()
                for identifier in migration_ids(text)}
    identifiers = {folder: initial_id(files) for folder, files in remaining.items()
                   if files != original.get(folder)}
    invalid = {folder for folder, identifier in identifiers.items() if not identifier}
    invalid.update(removed)
    declared = {line.rstrip() for note in change_notes(base, head)
                for line in section(note, IMPACT_HEADING).splitlines()}
    problems.extend((folder, "Keep one Initial, its matching designer and a model snapshot. See tools/ef/README.md.")
                    for folder in sorted(invalid))
    for path in changes:
        folder, name = path.rsplit("/", 1)
        if folder in invalid:
            continue
        impact = "Recreate" if folder in original else "New"
        declaration = f"- {impact} `{folder}`"
        if not name.endswith("ModelSnapshot.cs") and identifiers.get(folder) in previous:
            problems.append((path, "Regenerate Initial with a new migration ID. See tools/ef/README.md."))
        elif declaration not in declared:
            problems.append((path, f"Add '{declaration}' to a new change note. See tools/ef/README.md."))
    return problems


def files(commit: str) -> dict[str, str]:
    tree = blobs(commit)
    ids = {path: blob for path, (blob, _) in tree.items()
           if is_migration(path) or (path.startswith(NOTES) and path.endswith(".md"))}
    texts = read_blobs(sorted(set(ids.values())))
    # Only project paths are needed to group the migrations compiled into the same assembly.
    projects = {path: "" for path in tree if path.endswith(".csproj")}
    return projects | {path: texts[blob] for path, blob in ids.items()}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True)
    parser.add_argument("--head", default="HEAD")
    arguments = parser.parse_args()
    changes = find_changes(files(arguments.base), files(arguments.head), frozen=FROZEN)
    for path, problem in changes:
        print(f"::error file={path}::{problem}")
    return 1 if changes else 0


if __name__ == "__main__":
    sys.exit(main())
