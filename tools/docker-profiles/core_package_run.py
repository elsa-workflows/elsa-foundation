#!/usr/bin/env python3
"""Write the single package-run manifest for the Core Server and Studio pair.

One package job runs these commands in order:

  resolver-context  export the source's profile builder with the digest-pinned SDK
  resolve-feed      inside that builder: run the real profile assembler online and
                    keep every package its restore used, as the offline Server feed
  pack-studio       pack the Studio Core packages from the same source
  manifest          copy the versions, feed and Studio packages beside manifest.json,
                    which pins each file by SHA-256 and both Foundations by digest

plan_core_pair.py reads the manifest. The native builds restore offline from the
feed, so a package missing from it fails the build.
"""

import argparse
import base64
import contextlib
import hashlib
import importlib.machinery
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import types
import xml.etree.ElementTree as ET
import zipfile

import oci_layout
import plan_core_pair


ROOT = plan_core_pair.ROOT
STUDIO_PROFILE = ROOT / plan_core_pair.STUDIO / "core"
IDENTITIES = ROOT / "tools/ci/studio-package-identities.json"
SOURCE_SHA = re.compile(r"[0-9a-f]{40}\Z")
VERSION = re.compile(r"[0-9]+(?:\.[0-9]+){2,3}(?:-[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*)?\Z")
RUN_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*\Z")
LOCKS = ("packages.lock.json", "nuplane.lock.json")


def sha256(path):
    return plan_core_pair.file_digest(path)


def resolver_context(commit, sdk_image, output):
    """The source files and pinned builder recipe the native Server builds use."""
    if not SOURCE_SHA.fullmatch(commit) or not plan_core_pair.IMAGE.fullmatch(sdk_image):
        raise ValueError("Use a full source SHA and a digest-pinned SDK image")
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    plan_core_pair.export_source(ROOT, commit, output)
    return plan_core_pair.pinned_builder(output, sdk_image)


def load_assembler(path):
    loader = importlib.machinery.SourceFileLoader("elsa_profile_assembler", str(path))
    spec = importlib.util.spec_from_loader(loader.name, loader)
    module = importlib.util.module_from_spec(spec)
    loader.exec_module(module)
    return module


def collect_feed(assets, packages, feed):
    """Copy every package archive the restore graph used, checked against NuGet's own SHA-512."""
    feed.mkdir(parents=True)
    collected = []
    for identity, library in sorted(assets["libraries"].items(), key=lambda item: item[0].casefold()):
        if library.get("type") != "package":
            raise ValueError(f"Unexpected {library.get('type')} library in the profile restore: {identity}")
        package_id, version = identity.split("/", 1)
        name = f"{package_id.lower()}.{version.lower()}.nupkg"
        archive = packages / library["path"] / name
        recorded = (packages / library["path"] / f"{name}.sha512").read_text(encoding="ascii").strip()
        with archive.open("rb") as stream:
            digest = hashlib.sha512()
            for chunk in iter(lambda: stream.read(1024 * 1024), b""):
                digest.update(chunk)
        if base64.b64encode(digest.digest()).decode("ascii") != recorded:
            raise ValueError(f"{name} differs from the SHA-512 its restore recorded")
        target = feed / name
        if target.exists():
            raise ValueError(f"Two restore libraries map to {name}")
        shutil.copyfile(archive, target)
        collected.append({"id": package_id, "version": version, "sha256": sha256(target)})
    if not collected:
        raise ValueError("The profile restore used no packages")
    return collected


def resolve_feed(assembler_path, profile, output):
    """Run the assembler's own online assemble and keep its restore folder."""
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    assembler = load_assembler(assembler_path)
    with tempfile.TemporaryDirectory(prefix="core-feed-") as temporary:
        work = Path(temporary)
        restore = work / "restore"
        restore.mkdir()

        @contextlib.contextmanager
        def kept_directory(**_):
            yield str(restore)

        # The assembler restores into a temporary directory it deletes. Keep that one directory.
        assembler.tempfile = types.SimpleNamespace(TemporaryDirectory=kept_directory)
        arguments = argparse.Namespace(output=work / "assembled", allow_add_ons=False, appsettings_directory=None,
                                       locked=False, packs_directory=assembler.TOOL_DIRECTORY / "packs",
                                       nuget_config=None)
        previous = Path.cwd()
        os.chdir(profile)
        try:
            assembler.assemble(arguments)
        finally:
            os.chdir(previous)
        assets = json.loads((restore / "obj" / "project.assets.json").read_text(encoding="utf-8"))
        stage = work / "resolved"
        packages = collect_feed(assets, restore / "packages", stage / "feed")
        (stage / "locks").mkdir()
        for lock in LOCKS:
            shutil.copyfile(work / "assembled" / lock, stage / "locks" / lock)
        plan_core_pair.write_json(stage / "feed.json", {"packages": packages})
        # In the resolver container the output is a bind mount, so this move copies across devices.
        oci_layout.place(stage, output)
    return packages


def pack_studio(profile, version, output, identities=IDENTITIES, run=subprocess.run):
    """Pack exactly the Studio profile's packages at the Studio version."""
    if not VERSION.fullmatch(version):
        raise ValueError(f"Use an exact Studio package version: {version}")
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    projects = {entry["id"]: entry["project"] for entry in json.loads(identities.read_bytes())["packable_projects"]}
    package_ids = (profile / "packages.txt").read_text(encoding="utf-8").split()
    missing = [package_id for package_id in package_ids if package_id not in projects]
    if missing:
        raise ValueError(f"No packable project for {', '.join(missing)}")
    with tempfile.TemporaryDirectory(prefix="core-studio-pack-") as temporary:
        for package_id in package_ids:
            run(["dotnet", "pack", str(ROOT / projects[package_id]), "-c", "Release",
                 f"-p:RestoreConfigFile={ROOT / 'studio/NuGet.config'}", f"-p:Version={version}",
                 f"-p:PackageOutputPath={temporary}"], check=True, cwd=ROOT)
        archives = []
        for package_id in package_ids:
            name = f"{package_id}.{version}.nupkg"
            matches = [path for path in Path(temporary).iterdir() if path.name.casefold() == name.casefold()]
            if len(matches) != 1:
                raise ValueError(f"Packing produced {len(matches)} archives named {name}")
            archives.append((matches[0], name))
        stage = Path(temporary) / "studio-packages"
        stage.mkdir()
        for archive, name in archives:
            shutil.copyfile(archive, stage / name)
        oci_layout.place(stage, output)
    return package_ids


def write_manifest(output, pins, versions, resolved, studio_packages, studio_profile=STUDIO_PROFILE):
    """Lay out the package run and return the SHA-256 of its manifest.

    RESOLVED is the resolve-feed output. Its online locks are kept beside the
    manifest and pinned by it, so the native offline builds can be compared with them.
    """
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    if not SOURCE_SHA.fullmatch(pins["source_sha"]):
        raise ValueError("The package run must name a full Git source SHA")
    if not RUN_ID.fullmatch(pins["package_run_id"]):
        raise ValueError("Invalid package run ID")
    if not VERSION.fullmatch(pins["studio_version"]):
        raise ValueError(f"Use an exact Studio version: {pins['studio_version']}")
    for key in ("server_foundation", "studio_foundation", "server_builder_sdk", "foundation_runtime_base"):
        if not plan_core_pair.IMAGE.fullmatch(pins[key]):
            raise ValueError(f"{key} must be pinned by digest")
    expected = {f"{package_id}.{pins['studio_version']}.nupkg".casefold()
                for package_id in (studio_profile / "packages.txt").read_text(encoding="utf-8").split()}
    supplied = {path.name.casefold(): path for path in studio_packages.iterdir()}
    if set(supplied) != expected:
        raise ValueError(f"Studio packages must be exactly {sorted(expected)}, found {sorted(supplied)}")
    copies = {plan_core_pair.VERSIONS: versions}
    copies.update({f"server/feed/{path.name}": path for path in sorted((resolved / "feed").glob("*.nupkg"))})
    copies.update({f"studio/{path.name}": path for path in sorted(supplied.values())})
    if len(copies) == len(supplied) + 1:
        raise ValueError("The Server feed is empty")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".core-package-run-", dir=output.parent) as temporary:
        stage = Path(temporary) / "run"
        files = {}
        for name, source in copies.items():
            target = stage / name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, target)
            files[name] = sha256(target)
        (stage / "online-locks").mkdir()
        online_locks = {}
        for lock in LOCKS:
            shutil.copyfile(resolved / "locks" / lock, stage / "online-locks" / lock)
            online_locks[lock] = sha256(stage / "online-locks" / lock)
        shutil.copyfile(resolved / "feed.json", stage / "feed.json")
        plan_core_pair.write_json(stage / "manifest.json", {**pins, "online_locks": online_locks, "files": files})
        digest = sha256(stage / "manifest.json")
        stage.rename(output)
    return digest


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    command = commands.add_parser("resolver-context")
    command.add_argument("--commit", required=True)
    command.add_argument("--sdk-image", required=True)
    command.add_argument("--output", type=Path, required=True)
    command = commands.add_parser("resolve-feed")
    command.add_argument("--assembler", type=Path, default=Path("/opt/elsa-profile/elsa-profile"))
    command.add_argument("--profile", type=Path, required=True, help="directory holding the profile's packages.txt")
    command.add_argument("--output", type=Path, required=True)
    command = commands.add_parser("pack-studio")
    command.add_argument("--version", required=True)
    command.add_argument("--output", type=Path, required=True)
    command = commands.add_parser("manifest")
    for option in ("source-sha", "package-run-id", "studio-version", "server-foundation", "studio-foundation",
                   "server-builder-sdk", "foundation-runtime-base", "server-versions-run-id"):
        command.add_argument(f"--{option}", required=True)
    command.add_argument("--versions", type=Path, required=True)
    command.add_argument("--resolved", type=Path, required=True, help="the resolve-feed output directory")
    command.add_argument("--studio-packages", type=Path, required=True)
    command.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        if args.command == "resolver-context":
            print(resolver_context(args.commit, args.sdk_image, args.output))
        elif args.command == "resolve-feed":
            print(f"Collected {len(resolve_feed(args.assembler, args.profile, args.output))} Server packages")
        elif args.command == "pack-studio":
            pack_studio(STUDIO_PROFILE, args.version, args.output)
        else:
            pins = {key: getattr(args, key) for key in (
                "source_sha", "package_run_id", "studio_version", "server_foundation", "studio_foundation",
                "server_builder_sdk", "foundation_runtime_base", "server_versions_run_id")}
            print(write_manifest(args.output, pins, args.versions, args.resolved, args.studio_packages))
    except (OSError, ValueError, KeyError, TypeError, ET.ParseError, zipfile.BadZipFile,
            subprocess.CalledProcessError) as error:
        parser.exit(1, f"Core package run failed: {error}\n")


if __name__ == "__main__":
    main()
