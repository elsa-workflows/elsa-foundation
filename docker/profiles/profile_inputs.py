"""Reads what a server profile is made of: its package list, the versions of the packages this repository builds, and settings files."""

import json
import re
import xml.etree.ElementTree as ET


PACKAGE_ID = r"[A-Za-z0-9_][A-Za-z0-9._-]*"
VERSION = r"[0-9]+(?:\.[0-9]+){2,3}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?"
ROOT_LINE = re.compile(rf"({PACKAGE_ID})(?:\s+\[({VERSION})\])?")
PACK_REFERENCE = re.compile(r"@([a-z0-9]+(?:-[a-z0-9]+)*)")
PROJECT_CONDITION = re.compile(rf"'\$\(MSBuildProjectName\)' == '({PACKAGE_ID})'")
JSONC_TOKEN = re.compile(r'("(?:\\.|[^"\\])*")|//[^\r\n]*|/\*.*?\*/', re.DOTALL)


def read_settings(path):
    """Read an appsettings file, which can have comments."""
    return json.loads(JSONC_TOKEN.sub(lambda token: token[1] or "", path.read_text(encoding="utf-8-sig")))


def read_versions(path):
    versions = {}
    for group in ET.parse(path).getroot().findall("PropertyGroup"):
        version = group.findtext("ElsaComputedPackageVersion")
        if version is None:
            continue
        project = PROJECT_CONDITION.fullmatch(group.get("Condition", ""))
        if project is None or re.fullmatch(VERSION, version) is None:
            raise ValueError(f"Invalid package version group in {path}: {group.attrib}")
        package_id = project[1]
        if package_id.lower() in versions:
            raise ValueError(f"Duplicate version for {package_id} in {path}")
        versions[package_id.lower()] = (package_id, version)
    if not versions:
        raise ValueError(f"No computed package versions found in {path}")
    return versions


def manifest_lines(path):
    for number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), start=1):
        line = line.partition("#")[0].strip()
        if line:
            yield line, f"{path}:{number}"


def expand_pack_references(path, packs_directory):
    included = {}
    for line, location in manifest_lines(path):
        if not line.startswith("@"):
            yield line, location
            continue
        reference = PACK_REFERENCE.fullmatch(line)
        if reference is None:
            raise ValueError(f"{location} must use a pack name like '@workflow-engine'")
        if line in included:
            raise ValueError(f"{location} repeats pack {line}, first included at {included[line]}")
        included[line] = location
        pack = packs_directory / f"{reference[1]}.txt"
        if not pack.is_file():
            raise ValueError(f"{location} references unknown pack {line}: expected {pack}")
        entries = list(manifest_lines(pack))
        if not entries:
            raise ValueError(f"{location} references empty pack {line}: {pack}")
        for entry, entry_location in entries:
            if entry.startswith("@"):
                raise ValueError(f"{entry_location} contains a nested pack reference; include it at {path} instead")
            yield entry, entry_location


def read_roots(path, versions, packs_directory):
    roots = {}
    locations = {}
    for line, location in expand_pack_references(path, packs_directory):
        root = ROOT_LINE.fullmatch(line)
        if root is None:
            raise ValueError(f"{location} must contain a package ID or an exact 'ID [version]' pin")
        package_id, explicit_version = root.groups()
        key = package_id.lower()
        computed = versions.get(key)
        if computed and explicit_version and explicit_version.lower() != computed[1].lower():
            raise ValueError(f"{location} pins {package_id} to {explicit_version}, version plan has {computed[1]}")
        if not explicit_version and not computed:
            raise ValueError(f"{location} needs an exact version pin for {package_id}; it is absent from the builder's version plan")
        resolved = computed or (package_id, explicit_version)
        if key in roots:
            first_version = roots[key][1]
            if first_version.lower() != resolved[1].lower():
                raise ValueError(
                    f"{location} pins {package_id} to {resolved[1]}, conflicting with {first_version} at {locations[key]}"
                )
            raise ValueError(f"{location} repeats {package_id}, first listed at {locations[key]}")
        roots[key] = resolved
        locations[key] = location
    if not roots:
        raise ValueError(f"{path} must name at least one package")
    return roots
