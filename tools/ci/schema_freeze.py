#!/usr/bin/env python3
"""Fail a pull request that changes the database schema, which is frozen for 4.0 (tools/ef/README.md).

ModuleMigrationTests fails when a model no longer matches its migration, so comparing the migrations and their snapshots
is enough. Files are compared by what they do to a database: a module may move, and a context may get another name.
"""

from __future__ import annotations

import argparse
import re
import sys

from new_mess import blobs, read_blobs

MIGRATION = re.compile(r"/src/(?:.+/)?Migrations/.+\.cs$")
NAMES = re.compile(
    r"^\s*(?:using [\w.]+;|namespace [\w.]+;?|\[DbContext\(typeof\(\w+\)\)\]|(?:public )?partial class \w+(?: : \w+)?)[ \r]*\n",
    re.MULTILINE)
# Preview packages that no released database contains yet, so their tables may still change.
PREVIEW_MODULES = ("modules/PacedCalls/",)
FROZEN = ("The database schema is frozen for 4.0, so this file can't be added, changed or deleted. After a rename, leave the "
          "entity names in it as they are. See tools/ef/README.md.")


def is_migration(path: str) -> bool:
    return bool(MIGRATION.search(path)) and "/tests/" not in path and not path.startswith(PREVIEW_MODULES)


def find_changes(base: dict[str, str], head: dict[str, str]) -> list[tuple[str, str]]:
    old = {path: NAMES.sub("", text) for path, text in base.items()}
    new = {path: NAMES.sub("", text) for path, text in head.items()}
    changed = {path for path, text in new.items() if text not in old.values()}
    deleted = {path for path, text in old.items() if text not in new.values() and path not in new}
    return [(path, FROZEN) for path in sorted(changed | deleted)]


def migrations(commit: str) -> dict[str, str]:
    ids = {path: blob for path, (blob, _) in blobs(commit).items() if is_migration(path)}
    texts = read_blobs(sorted(set(ids.values())))
    return {path: texts[blob] for path, blob in ids.items()}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True)
    parser.add_argument("--head", default="HEAD")
    arguments = parser.parse_args()
    changes = find_changes(migrations(arguments.base), migrations(arguments.head))
    for path, problem in changes:
        print(f"::error file={path}::{problem}")
    return 1 if changes else 0


if __name__ == "__main__":
    sys.exit(main())
