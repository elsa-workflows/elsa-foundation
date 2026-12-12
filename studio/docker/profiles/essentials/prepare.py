#!/usr/bin/env python3
"""Create a Studio profile Docker build context from Studio package archives."""

import argparse
import base64
import hashlib
import json
from pathlib import Path
import re
import shutil
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile


PROFILE = Path(__file__).resolve().parent
PROFILE_FEEDS = {"essentials": "studio-essentials-packages", "core": "studio-core-packages"}
PROFILE_ROOT = "/studio-profile"
PROFILE_TIME = "1970-01-01T00:00:00Z"


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")


def resolve_feed(profile):
    marker = profile / "profile-id.txt"
    identity = marker.read_text(encoding="utf-8").strip() if marker.exists() else "essentials"
    if identity not in PROFILE_FEEDS:
        raise ValueError(f"Unknown Studio profile identity: {identity!r}")
    return PROFILE_FEEDS[identity]


def stage_packages(archives, version, output, profile, feed):
    package_ids = (profile / "packages.txt").read_text(encoding="utf-8").split()
    package_directory = output / "packages"
    package_directory.mkdir()
    lock_entries = []
    for package_id in package_ids:
        filename = f"{package_id}.{version}.nupkg"
        matches = [path for path in archives.iterdir() if path.name.lower() == filename.lower()]
        if len(matches) != 1:
            raise ValueError(f"Expected one {filename} in {archives}, found {len(matches)}")
        baked_archive = package_directory / filename.lower()
        shutil.copyfile(matches[0], baked_archive)
        with zipfile.ZipFile(baked_archive) as archive:
            nuspecs = [name for name in archive.namelist() if name.lower() == f"{package_id.lower()}.nuspec"]
            if len(nuspecs) != 1:
                raise ValueError(f"Expected one {package_id}.nuspec in {matches[0]}")
            spec = ET.fromstring(archive.read(nuspecs[0]))
            identity = (spec.findtext("./{*}metadata/{*}id"), spec.findtext("./{*}metadata/{*}version"))
            if identity != (package_id, version):
                raise ValueError(f"{matches[0]} contains {identity}, expected {package_id} {version}")
        digest = base64.b64encode(hashlib.sha512(baked_archive.read_bytes()).digest()).decode("ascii")
        lock_entries.append({
            "id": package_id,
            "version": version,
            "feed": feed,
            "hash": f"sha512:{digest}",
            "timestamp": PROFILE_TIME,
        })
    write_json(output / "nuplane.lock.json", {
        "schemaVersion": "2.0", "generatedAt": PROFILE_TIME, "packages": lock_entries,
    })
    write_json(output / "desired.json", {
        "schemaVersion": "1.0",
        "generatedAtUtc": PROFILE_TIME,
        "packages": [
            {"id": entry["id"], "version": entry["version"], "sourceHint": entry["feed"]}
            for entry in lock_entries
        ],
    })
    (output / "version").write_text(version + "\n", encoding="utf-8")


def stage_configuration(output, settings_directory, feed):
    settings = json.loads((settings_directory / "appsettings.json").read_text(encoding="utf-8"))
    host_id = settings.get("Studio", {}).get("HostId")
    for identity, canonical_feed in PROFILE_FEEDS.items():
        if host_id == f"studio-{identity}" and feed != canonical_feed:
            raise ValueError(f"Studio host identity {host_id!r} conflicts with selected feed {feed!r}")
    nuplane = settings.setdefault("Nuplane", {})
    nuplane["DesiredState"] = {"Manifest": {"Enabled": True, "Path": f"{PROFILE_ROOT}/desired.json"}}
    nuplane["LockFile"] = {"Mode": "Enforce", "Path": f"{PROFILE_ROOT}/nuplane.lock.json", "FailOnHashMismatch": True}
    write_json(output / "appsettings.json", settings)

    management = json.loads((settings_directory / "nuplane-management.json").read_text(encoding="utf-8"))
    feeds = management["Nuplane"]["Setup"]["Feeds"]
    if any(entry["Name"].casefold() in PROFILE_FEEDS.values() for entry in feeds):
        raise ValueError("The baked Studio package feed is supplied by the profile assembler")
    feeds.append({
        "Name": feed,
        "Trust": "Trusted",
        "DirectoryPath": f"{PROFILE_ROOT}/packages",
        "Directory": {"Role": "Cache", "Watch": False},
    })
    write_json(output / "nuplane-management.json", management)
    for name in ("shells.json", "appsettings.Development.json"):
        shutil.copyfile(settings_directory / name, output / name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archives", type=Path, help="directory of official or locally packed Studio .nupkg files")
    parser.add_argument("--profile-source", type=Path, default=PROFILE,
                        help="verified source directory providing the package list, settings and Dockerfile")
    parser.add_argument("--version", required=True, help="Studio version shared by the Foundation image and packages")
    parser.add_argument("--output", required=True, type=Path, help="new directory for the standalone Docker build context")
    args = parser.parse_args()
    if not re.fullmatch(r"[0-9]+(?:\.[0-9]+){2,3}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?", args.version):
        parser.error("Use an exact Studio package version")
    try:
        if args.output.exists():
            raise ValueError(f"Output directory already exists: {args.output}")
        args.output.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix="elsa-studio-profile-", dir=args.output.parent) as temporary:
            directory = Path(temporary) / "context"
            payload = directory / "profile"
            payload.mkdir(parents=True)
            feed = resolve_feed(args.profile_source)
            stage_packages(args.archives, args.version, payload, args.profile_source, feed)
            stage_configuration(directory, args.profile_source / "settings", feed)
            shutil.copyfile(args.profile_source / "Dockerfile", directory / "Dockerfile")
            directory.rename(args.output)
    except (OSError, ValueError, ET.ParseError, zipfile.BadZipFile) as error:
        print(f"Studio profile preparation failed: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
