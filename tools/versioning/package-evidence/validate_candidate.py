"""Validate the staged new-build NuGet packages for an offline candidate plan."""
import argparse
import hashlib
import json
from pathlib import Path, PureWindowsPath
import re
from tempfile import TemporaryFile
import xml.etree.ElementTree as ET
import zipfile
import zlib

from collect import FINGERPRINT_ENTRY, framework, read_nuspec, sha256


PACKAGE_ID = re.compile(r"[A-Za-z0-9._-]+")
STABLE_VERSION = re.compile(r"(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}")
BOUNDED_RANGE = re.compile(r"\[\s*([0-9.]+)\s*,\s*([0-9.]+)\s*\)")
COMMIT = re.compile(r"(?:[a-f0-9]{40}|[a-f0-9]{64})")
DIGEST = re.compile(r"[a-f0-9]{64}")
FINGERPRINT = re.compile(r"sha256:[a-f0-9]{64}")


def unique_members(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"Duplicate JSON member '{key}'")
        result[key] = value
    return result


def matches(pattern, value):
    return isinstance(value, str) and pattern.fullmatch(value) is not None


def package_ids(values, field):
    if not isinstance(values, list) or not all(matches(PACKAGE_ID, value) for value in values):
        raise ValueError(f"{field} must contain package IDs")
    ids = {value.lower() for value in values}
    if len(ids) != len(values):
        raise ValueError(f"{field} contains duplicate package IDs")
    return ids


def is_project_path(value):
    return (isinstance(value, str) and value.endswith(".csproj") and
            "\\" not in value and "\0" not in value and not PureWindowsPath(value).drive and
            all(part not in ("", ".", "..") for part in value.split("/")))


def read_plan(contents):
    plan = json.loads(contents, object_pairs_hook=unique_members)
    if (not isinstance(plan, dict) or type(plan.get("schema_version")) is not int or
            plan["schema_version"] != 1 or plan.get("kind") != "ga-candidate"):
        raise ValueError("Expected a schema 1 ga-candidate plan")
    pins = plan.get("pins")
    if (not isinstance(pins, dict) or not matches(COMMIT, pins.get("source_commit")) or
            not matches(COMMIT, pins.get("publish_state_revision")) or not matches(DIGEST, pins.get("dependency_map_sha256"))):
        raise ValueError("Candidate plan is missing exact source, ledger or map pins")
    first_party = package_ids(plan.get("first_party_package_ids"), "first_party_package_ids")
    approved = package_ids(plan.get("approved_package_ids"), "approved_package_ids")
    if not approved <= first_party:
        raise ValueError("Approved package IDs must belong to the pinned first-party inventory")

    rows = plan.get("packages")
    if not isinstance(rows, list) or not rows:
        raise ValueError("Candidate plan is missing selected packages")
    selected = {}
    selected_paths = set()
    for row in rows:
        if (not isinstance(row, dict) or not matches(PACKAGE_ID, row.get("package_id")) or
                not matches(STABLE_VERSION, row.get("version")) or not matches(FINGERPRINT, row.get("fingerprint")) or
                type(row.get("requires_build")) is not bool):
            raise ValueError("Candidate package rows require an ID, stable version, fingerprint and build decision")
        project_path = row.get("project_path")
        if not is_project_path(project_path):
            raise ValueError("Candidate package rows require a repo-relative project_path")
        package_id = row["package_id"].lower()
        if package_id not in approved or package_id in selected:
            raise ValueError(f"Candidate package {row['package_id']} is unapproved or duplicated")
        path_key = project_path.casefold()
        if path_key in selected_paths:
            raise ValueError(f"Duplicate selected project_path '{project_path}'")
        selected_paths.add(path_key)
        selected[package_id] = row

    build_projects = plan.get("build_projects")
    if not isinstance(build_projects, list) or not all(is_project_path(project) for project in build_projects):
        raise ValueError("build_projects must be an array of repo-relative project paths")
    if len({project.casefold() for project in build_projects}) != len(build_projects):
        raise ValueError("build_projects contains duplicate project paths")
    if set(build_projects) != {row["project_path"] for row in selected.values() if row["requires_build"]}:
        raise ValueError("build_projects must match the project paths of exactly the rows requiring a build")
    return pins, selected, first_party


def require_element(parent, tag, name):
    elements = parent.findall("{*}" + tag)
    if len(elements) != 1:
        raise ValueError(f"{name} requires exactly one {tag} element")
    return elements[0]


def require_fingerprint(archive, expected, name):
    fingerprint = json.loads(archive.read(FINGERPRINT_ENTRY), object_pairs_hook=unique_members)
    if (not isinstance(fingerprint, dict) or type(fingerprint.get("schema_version")) is not int or
            fingerprint["schema_version"] != 1 or fingerprint.get("fingerprint") != expected):
        raise ValueError(f"{name} does not carry the planned input fingerprint")


def capture_package(path, contents):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        while block := stream.read(1024 * 1024):
            digest.update(block)
            contents.write(block)
    return digest.hexdigest()


def check_group(dependencies, selected, first_party, name):
    seen = set()
    for dependency in dependencies:
        package_id = dependency.get("id")
        if dependency.tag.rsplit("}", 1)[-1] != "dependency" or not matches(PACKAGE_ID, package_id):
            raise ValueError(f"{name} has a malformed nuspec dependency")
        key = package_id.lower()
        if key in seen:
            raise ValueError(f"{name} lists dependency {package_id} more than once in one group")
        seen.add(key)
        if key not in first_party:
            continue
        if key not in selected:
            raise ValueError(f"{name} depends on unselected first-party package {package_id}")
        floor = selected[key]["version"]
        ceiling = f"{int(floor.split('.')[0]) + 1}.0.0"
        actual = BOUNDED_RANGE.fullmatch(dependency.get("version", ""))
        if actual is None or actual.groups() != (floor, ceiling):
            raise ValueError(f"{name} must depend on {package_id} at [{floor}, {ceiling})")


def check_dependencies(metadata, selected, first_party, name):
    sections = metadata.findall("{*}dependencies")
    if len(sections) > 1:
        raise ValueError(f"{name} contains duplicate nuspec dependency sections")
    if not sections:
        return

    grouped = set()
    ungrouped = []
    for item in sections[0]:
        if item.tag.rsplit("}", 1)[-1] == "group":
            target = framework(item)
            if target in grouped:
                raise ValueError(f"{name} contains duplicate dependency group '{target}'")
            grouped.add(target)
            check_group(item, selected, first_party, name)
        else:
            ungrouped.append(item)
    check_group(ungrouped, selected, first_party, name)


def validate_staged(plan_path, staging):
    plan_bytes = plan_path.read_bytes()
    pins, selected, first_party = read_plan(plan_bytes)
    wanted = {key for key, row in selected.items() if row["requires_build"]}
    validated = {}

    for path in sorted(staging.iterdir()):
        if path.suffix.lower() != ".nupkg":
            continue
        if not path.is_file() or path.is_symlink():
            raise ValueError(f"{path.name} must be a regular staged nupkg")
        # Inspect and hash the same captured bytes, never reopen the staged path for a digest.
        name = path.name
        with TemporaryFile() as contents:
            digest = capture_package(path, contents)
            contents.seek(0)
            with zipfile.ZipFile(contents) as archive:
                _, nuspec = read_nuspec(archive, name, case_insensitive=True)
                metadata = require_element(nuspec, "metadata", name)
                package_id = require_element(metadata, "id", name).text
                if not matches(PACKAGE_ID, package_id):
                    raise ValueError(f"{name} has an invalid package ID")
                key = package_id.lower()
                if key not in wanted or key in validated:
                    raise ValueError(f"{name} has an unexpected or duplicate staged package ID {package_id}")
                expected = selected[key]
                if require_element(metadata, "version", name).text != expected["version"]:
                    raise ValueError(f"{name} does not carry the planned stable version {expected['version']}")
                if require_element(metadata, "repository", name).get("commit") != pins["source_commit"]:
                    raise ValueError(f"{name} does not carry the pinned source commit")
                require_fingerprint(archive, expected["fingerprint"], name)
                check_dependencies(metadata, selected, first_party, name)

        validated[key] = {"package_id": expected["package_id"], "version": expected["version"],
                          "name": name, "sha256": digest}

    missing = wanted - validated.keys()
    if missing:
        raise ValueError("Missing staged packages: " + ", ".join(selected[key]["package_id"] for key in sorted(missing)))
    return {"schema_version": 1, "kind": "ga-candidate-staged-packages", "source_commit": pins["source_commit"],
            "candidate_plan_sha256": sha256(plan_bytes), "packages": [validated[key] for key in sorted(validated)]}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path, help="JSON from the offline candidate-plan command")
    parser.add_argument("staging", type=Path, help="directory containing the top-level new-build nupkgs")
    args = parser.parse_args()
    try:
        receipt = validate_staged(args.plan, args.staging)
    except (ValueError, KeyError, OSError, RuntimeError, ET.ParseError, zipfile.BadZipFile, zlib.error) as error:
        parser.exit(1, f"Staged candidate package validation failed: {error}\n")
    print(json.dumps(receipt, indent=2))
