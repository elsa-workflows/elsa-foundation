"""Verify retained stable NuGet packages against pinned subjects and original signed inventories."""
import argparse
import json
from pathlib import Path
import re
import subprocess
from tempfile import TemporaryDirectory
import xml.etree.ElementTree as ET
import zipfile
import zlib

from collect import read_nuspec, sha256
from validate_candidate import (DIGEST, PACKAGE_ID, capture_package, matches, read_plan, require_element,
                                require_fingerprint, unique_members)
from verify import signed_inventory


SUBJECT_VERSION = re.compile(r"[0-9][A-Za-z0-9.+-]*")
PRODUCER_COMMIT = re.compile(r"[a-f0-9]{40}")
RUN_NUMBER = re.compile(r"[1-9][0-9]*")


def retained_subjects(receipts, wanted):
    retained = {}
    for path, pin in receipts:
        path = Path(path)
        contents = path.read_bytes()
        if not matches(DIGEST, pin) or sha256(contents) != pin:
            raise ValueError(f"{path.name} differs from its pinned subject manifest digest")
        subjects = json.loads(contents, object_pairs_hook=unique_members)
        if not isinstance(subjects, list):
            raise ValueError(f"{path.name} must contain a subject array")

        seen = set()
        for subject in subjects:
            if (not isinstance(subject, dict) or not matches(PACKAGE_ID, subject.get("id")) or
                    not matches(SUBJECT_VERSION, subject.get("version")) or not matches(DIGEST, subject.get("sha256"))):
                raise ValueError(f"{path.name} has an invalid subject identity or SHA-256")
            package_id, version, name = subject["id"], subject["version"], subject.get("name")
            if not isinstance(name, str) or name.lower() != f"{package_id}.{version}.nupkg".lower():
                raise ValueError(f"{path.name} has an invalid subject filename for {package_id} {version}")
            key = package_id.lower()
            if key in seen:
                raise ValueError(f"{path.name} contains duplicate subject ID {package_id}")
            seen.add(key)
            if key not in wanted or wanted[key]["version"] != version:
                continue
            if key in retained:
                raise ValueError(f"More than one pinned manifest supplies {package_id} {version}")
            retained[key] = (subject, pin)

    missing = wanted.keys() - retained.keys()
    if missing:
        raise ValueError("Missing pinned retained subjects: " + ", ".join(wanted[key]["package_id"] for key in sorted(missing)))
    return retained


def verify_package(path, expected, subject):
    if not path.is_file() or path.is_symlink():
        raise ValueError(f"{path.name} must be a regular retained nupkg")

    # The existing signed reader takes a path. Give it a private copy of the exact bytes we inspected.
    with TemporaryDirectory() as scratch:
        captured = Path(scratch) / path.name
        with captured.open("xb") as stream:
            digest = capture_package(path, stream)
        if digest != subject["sha256"]:
            raise ValueError(f"{path.name} differs from the original subject archive bytes")

        with zipfile.ZipFile(captured) as archive:
            _, nuspec = read_nuspec(archive, path.name, case_insensitive=True)
            metadata = require_element(nuspec, "metadata", path.name)
            if (require_element(metadata, "id", path.name).text != subject["id"] or
                    require_element(metadata, "version", path.name).text != expected["version"]):
                raise ValueError(f"{path.name} does not carry the planned retained stable identity")
            source = require_element(metadata, "repository", path.name).get("commit")
            if not matches(PRODUCER_COMMIT, source):
                raise ValueError(f"{path.name} has no original source commit in the nupkg")
            require_fingerprint(archive, expected["fingerprint"], path.name)

        inventory = signed_inventory(captured, digest=digest)

    producer = {}
    for entry in inventory["metadata"]["properties"]:
        name = entry["name"]
        if name in ("elsa:commit", "elsa:producer-run", "elsa:producer-attempt"):
            if name in producer:
                raise ValueError(f"{path.name} has an ambiguous signed producer property {name}")
            producer[name] = entry["value"]
    run, attempt = producer.get("elsa:producer-run"), producer.get("elsa:producer-attempt")
    if producer.get("elsa:commit") != source or not all(matches(RUN_NUMBER, value) for value in (run, attempt)):
        raise ValueError(f"{path.name} has no matching signed original source and run attempt")
    return {"package_id": expected["package_id"], "version": expected["version"], "name": path.name,
            "sha256": digest, "producer_source_commit": producer["elsa:commit"],
            "producer_run": run, "producer_attempt": attempt}


def verify_retained(plan_path, directory, receipts):
    plan_bytes = plan_path.read_bytes()
    pins, selected, _ = read_plan(plan_bytes)
    wanted = {key: row for key, row in selected.items() if not row["requires_build"]}
    subjects = retained_subjects(receipts, wanted)
    names = {subject["name"] for subject, _ in subjects.values()}
    paths = {path.name: path for path in directory.iterdir() if path.suffix.lower() == ".nupkg"}
    if paths.keys() != names:
        raise ValueError(f"Retained nupkg set differs from pinned subjects (missing: {sorted(names - paths.keys())}; "
                         f"unexpected: {sorted(paths.keys() - names)})")

    packages = []
    for key in sorted(wanted):
        subject, pin = subjects[key]
        result = verify_package(paths[subject["name"]], wanted[key], subject)
        packages.append({**result, "subject_manifest_sha256": pin})

    return {"schema_version": 1, "kind": "ga-candidate-retained-packages", "source_commit": pins["source_commit"],
            "candidate_plan_sha256": sha256(plan_bytes), "packages": packages}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path, help="JSON from the offline candidate-plan command")
    parser.add_argument("retained", type=Path, help="directory containing only the selected retained nupkgs")
    parser.add_argument("--subjects", metavar=("PATH", "SHA256"), nargs=2, action="append", default=[],
                        help="original subjects.json and its independently obtained SHA-256; repeat for distinct manifests")
    args = parser.parse_args()
    try:
        receipt = verify_retained(args.plan, args.retained, args.subjects)
    except (ValueError, KeyError, TypeError, OSError, RuntimeError, subprocess.SubprocessError,
            ET.ParseError, zipfile.BadZipFile, zlib.error) as error:
        parser.exit(1, f"Retained candidate package verification failed: {error}\n")
    print(json.dumps(receipt, indent=2))


if __name__ == "__main__":
    main()
