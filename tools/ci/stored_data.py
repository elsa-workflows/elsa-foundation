#!/usr/bin/env python3
"""Fail a pull request that changes what Elsa stores without saying what happens to the data that is already stored.

Tests compare the product with recorded files: the JSON of every stored document, the keys of the activities, the hashes
and the compiled executables. Whoever changes a stored form also has to change its record, and regenerating a file is
easily done without noticing what it means. So a record that is removed or changed needs a note, added in the same pull
request, that names the file and answers the two questions in HEADINGS. A new record needs none.
docs/serialization.md describes the steps.
"""

from __future__ import annotations

import argparse
from collections.abc import Callable, Iterator
import json
from pathlib import PurePosixPath
import re
import sys

from new_mess import blobs, read_blobs

NOTES = "/StoredData/Changes/"
IMPACT_HEADING = "What happens to stored data"
HEADINGS = ("What changes and why", IMPACT_HEADING)
HASH = re.compile(r"^expected$|(sha256|hash|signature|publicationId)$", re.IGNORECASE)
VALUES = re.compile(r" \{(.+)\}$")
NUMBER = re.compile(r"^(?P<place>.+) (?P<number>-?\d+) (?P<name>\w+)$")


def contract_records(name: str, text: str) -> Iterator[str]:
    """The indented lines, each with the heading above it, and each value of an enum as a record of its own."""
    heading = ""
    for line in text.splitlines():
        if not line.startswith(" "):
            heading = line
            continue
        if line.startswith("  no contract: "):
            continue
        values = VALUES.search(line)
        yield f"{heading}{line[:values.start()] if values else line}"
        for value in values[1].split(", ") if values else []:
            yield f"{heading}{line[:values.start()]} {value}"


def activity_records(name: str, text: str) -> Iterator[str]:
    """What a stored workflow says about an activity. How Studio shows the activity can change freely."""
    for activity in json.loads(text)["activities"]:
        key = activity["activityTypeKey"]
        yield key
        for direction in ("inputs", "outputs"):
            for member in activity[direction]:
                yield f"{key} {direction} {member['key']}: {member['type']} {member['collectionKind']}"
        for port in activity["outcomes"]["ports"]:
            yield f"{key} outcome {port}"
        if structure := activity["structure"]:
            yield f"{key} structure {structure['kind']} {structure['schemaVersion']}"
            for slot in structure["slots"]:
                yield f"{key} slot {slot['name']}: {slot['property']} {slot['collectionProperty']} {slot['childProperty']}"


def hash_records(name: str, text: str) -> Iterator[str]:
    """The hashes of each example. Which class computes them is no part of the record."""
    def examples(node):
        if isinstance(node, dict) and (hashes := {key: value for key, value in node.items() if HASH.search(key)}):
            label = " ".join(str(node[key]) for key in ("vendor", "family", "mask", "name") if key in node)
            yield f"{label} {json.dumps(hashes)}"
        elif isinstance(node, (dict, list)):
            for item in node.values() if isinstance(node, dict) else node:
                yield from examples(item)
    return examples(json.loads(text))


def whole_file(name: str, text: str) -> Iterator[str]:
    yield f"{name} {json.dumps(json.loads(text), sort_keys=True)}"


RECORDS: list[tuple[re.Pattern[str], Callable[[str, str], Iterator[str]]]] = [
    (re.compile(r"/StoredData/Contracts/[^/]+\.txt$"), contract_records),
    (re.compile(r"/activity-contract-surface\.baseline\.json$"), activity_records),
    (re.compile(r"/HashVectors/[^/]+-hash-vectors\.json$"), hash_records),
    (re.compile(r"/Fixtures/CompilerGoldens/[^/]+\.json$"), whole_file),
]


def reader(path: str) -> Callable[[str, str], Iterator[str]] | None:
    return next((read for pattern, read in RECORDS if pattern.search(path)), None)


def records(files: dict[str, str]) -> dict[str, str]:
    """Every record with the name of the file it is in. A record may move to another file."""
    result = {}
    for path, text in files.items():
        if read := reader(path):
            name = PurePosixPath(path).name
            result.update((record, name) for record in read(name, text))
    return result


def is_new_demand(record: str, base: dict[str, str]) -> bool:
    """Reading what is stored fails when an object that existed gets another required member."""
    parent = record.rpartition(".")[0]
    return record.endswith(": required") and any(old.startswith(f"{parent}.") for old in base)


def is_harmless(record: str, head: dict[str, str]) -> bool:
    """A member that is no longer required can still be read, and so can a number whose enum value got another name."""
    if record.endswith(": required"):
        return True
    if not (value := NUMBER.match(record)):
        return False
    others = [other for new in head if (other := NUMBER.match(new)) and other["place"] == value["place"]]
    return any(other["number"] == value["number"] for other in others) and all(other["name"] != value["name"] for other in others)


def section(note: str, heading: str) -> str:
    match = re.search(rf"^## {re.escape(heading)}\s*\n(.*?)(?=^## |\Z)", note, re.MULTILINE | re.DOTALL)
    return match[1].strip() if match else ""


def names(note: str, file: str) -> bool:
    return re.search(rf"(?<![\w-]){re.escape(file)}(?![\w-])", note) is not None


def change_notes(base: dict[str, str], head: dict[str, str]) -> list[str]:
    """Only a new note with both sections can explain a change in this diff."""
    old_names = {PurePosixPath(path).name for path in base if NOTES in path}
    old_texts = {text.strip() for path, text in base.items() if NOTES in path}
    return [text for path, text in head.items()
            if NOTES in path and PurePosixPath(path).name not in old_names and text.strip() not in old_texts
            and all(section(text, heading) for heading in HEADINGS)]


def find_unexplained(base: dict[str, str], head: dict[str, str]) -> list[tuple[str, str]]:
    old, new = records(base), records(head)
    changed: dict[str, list[str]] = {}
    for record, name in old.items():
        if record not in new and not is_harmless(record, new):
            changed.setdefault(name, []).append(f"- {record}")
    for record, name in new.items():
        if record not in old and is_new_demand(record, old):
            changed.setdefault(name, []).append(f"+ {record}")

    complete = change_notes(base, head)
    return [(name, "\n".join(lines)) for name, lines in sorted(changed.items()) if not any(names(note, name) for note in complete)]


def find_unversioned(base: dict[str, str], head: dict[str, str]) -> list[str]:
    """The activities with a version of their own that got another contract under it. A host refuses to start on a database
    that holds the old contract. The version of the others is that of their package, which moves with their code."""
    def activities(files: dict[str, str]) -> dict[tuple[str, str], str | None]:
        return {(activity["activityTypeKey"], activity["version"]): activity.get("contractHash")
                for path, text in files.items() if reader(path) is activity_records for activity in json.loads(text)["activities"]}
    old = activities(base)
    return [f"{key} {version}" for (key, version), contract in activities(head).items()
            if not version.endswith("-dev") and old.get((key, version)) not in (None, contract)]


def files(commit: str) -> dict[str, str]:
    ids = {path: blob for path, (blob, _) in blobs(commit).items() if reader(path) or NOTES in path}
    texts = read_blobs(sorted(set(ids.values())))
    return {path: texts[blob] for path, blob in ids.items()}


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True)
    parser.add_argument("--head", default="HEAD")
    arguments = parser.parse_args()
    base, head = files(arguments.base), files(arguments.head)
    unversioned = find_unversioned(base, head)
    for activity in unversioned:
        print(f"::error::{activity} has another contract than before. Give it a new [Version], or undo the change. When every activity is "
              "listed here, a new member of its description is in the hash: leave it out of the JSON at its default.")
    unexplained = find_unexplained(base, head)
    for name, lines in unexplained:
        print(f"::error::{name} no longer records what Elsa stored before this change. If you did not mean to change what is stored, "
              f"undo that. If you did, add a note to {NOTES[1:]} that names {name}. See docs/serialization.md.")
        print(lines if len(lines) < 5000 else f"{lines[:5000]}\n...")
    return 1 if unexplained or unversioned else 0


if __name__ == "__main__":
    sys.exit(main())
