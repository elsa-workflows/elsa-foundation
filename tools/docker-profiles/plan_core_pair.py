#!/usr/bin/env python3
"""Stage Core Server and Studio inputs and emit a local-only Buildx Bake plan.

The input manifest belongs to one package run. It records source_sha,
package_run_id, studio_version, server_foundation, server_builder_sdk and
studio_foundation (digest-pinned image references), and files (relative
path to SHA-256). List server/package-versions.props, server/feed/*.nupkg
for the complete offline Server feed, and studio/*.nupkg for the selected
Studio packages. Planning validates Server roots. The offline lock build
checks the transitive dependency closure.
Pass the manifest's SHA-256 from the package-run receipt. The planner
checks input bytes against that pin and records the staged input hashes.
With --foundation-layouts, DIRECTORY/server and DIRECTORY/studio are OCI
layouts holding the pinned Foundation indexes. The plan then reads both
Foundations from those layouts, so the build pulls no Foundation from a
registry. Pass --allow fs.read=DIRECTORY to docker buildx bake.

Inspect without building: cd OUTPUT && docker buildx bake -f bake.json --print
"""

import argparse
import hashlib
import io
import json
from pathlib import Path
import re
import runpy
import shutil
import subprocess
import sys
import tarfile
import tempfile

import oci_layout


ROOT = Path(__file__).resolve().parents[2]
SERVER = Path("docker/profiles")
STUDIO = Path("studio/docker/profiles")
VERSIONS = "server/package-versions.props"
PACKAGE = re.compile(r"(server/feed|studio)/[A-Za-z0-9][A-Za-z0-9._+-]*\.nupkg\Z")
SHA256 = re.compile(r"[0-9a-f]{64}\Z")
IMAGE = re.compile(r"[a-z0-9][a-z0-9._:/-]*@sha256:[0-9a-f]{64}\Z")
# Buildx can apply a recorded platform plan to the corresponding native worker.
PLATFORMS = ("linux/amd64", "linux/arm64")
FOUNDATIONS = {"server": "server_foundation", "studio": "studio_foundation"}
# Images carry no attestation manifests. Provenance is written beside them.
NO_ATTESTATIONS = ["type=provenance,disabled=true", "type=sbom,disabled=true"]


def file_digest(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def export_source(repo, revision, output):
    kind = subprocess.check_output(["git", "cat-file", "-t", revision], cwd=repo, text=True).strip()
    if kind != "commit":
        raise ValueError("The package run's source SHA must identify a Git commit")
    paths = ("global.json", "NuGet.config", SERVER / "builder.Dockerfile", SERVER / "prepare.py",
             SERVER / "packs", SERVER / "core", STUDIO / "essentials/prepare.py", STUDIO / "core")
    archive = subprocess.check_output(["git", "archive", "--format=tar", revision, "--", *paths], cwd=repo)
    with tarfile.open(fileobj=io.BytesIO(archive)) as source:
        for entry in source:
            if entry.isdir():
                continue
            path = Path(entry.name)
            if not entry.isfile() or path.is_absolute() or ".." in path.parts:
                raise ValueError(f"Unexpected source entry {entry.name}")
            target = output / path
            target.parent.mkdir(parents=True, exist_ok=True)
            with source.extractfile(entry) as contents, target.open("wb") as stream:
                shutil.copyfileobj(contents, stream)


def package_inputs(manifest_path, manifest_sha256, output):
    contents = manifest_path.read_bytes()
    if hashlib.sha256(contents).hexdigest() != manifest_sha256:
        raise ValueError("Package-run manifest does not match the pinned SHA-256")
    pin = json.loads(contents)
    if not re.fullmatch(r"[0-9a-f]{40}", pin["source_sha"]):
        raise ValueError("The package run must name a full Git source SHA")
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]*", pin["package_run_id"]):
        raise ValueError("Invalid package run ID")
    for image in ("server_foundation", "server_builder_sdk", "studio_foundation"):
        if not IMAGE.fullmatch(pin[image]):
            raise ValueError(f"{image} must be pinned by digest")

    files = pin["files"]
    if not isinstance(files, dict):
        raise ValueError("The package run must map file names to SHA-256 digests")
    if VERSIONS not in files:
        raise ValueError("The package run is missing Server package versions")
    names = set()
    for name, digest in sorted(files.items()):
        if (name != VERSIONS and not PACKAGE.fullmatch(name)) or not SHA256.fullmatch(digest):
            raise ValueError(f"Invalid package-run file pin: {name}")
        # A feed with case-only duplicates can select different archives on different platforms.
        if name.casefold() in names:
            raise ValueError(f"Duplicate package-run path: {name}")
        names.add(name.casefold())
        target = output / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(manifest_path.parent / name, target)
        if file_digest(target) != digest:
            raise ValueError(f"Package-run file does not match its pin: {name}")
    (output / "package-run.json").write_bytes(contents)
    return pin


def pinned_builder(source, sdk_image):
    """Write the profile builder recipe with its SDK base replaced by the digest-pinned SDK image."""
    builder = (source / SERVER / "builder.Dockerfile").read_text(encoding="utf-8")
    sdk_from = "FROM mcr.microsoft.com/dotnet/sdk:10.0\n"
    if builder.count(sdk_from) != 1:
        raise ValueError("Server profile builder recipe changed its SDK base")
    path = source / SERVER / "core-builder.Dockerfile"
    path.write_text(builder.replace(sdk_from, f"FROM {sdk_image}\n"), encoding="utf-8")
    return path


def foundation_contexts(layouts, pin, platform):
    """Map each pinned Foundation reference to its verified local OCI layout."""
    contexts, children = {}, {}
    for product, key in FOUNDATIONS.items():
        reference = pin[key]
        digest = reference.rsplit("@", 1)[1]
        layout = (layouts / product).resolve()
        child = oci_layout.verify(layout, digest)[platform]
        contexts[product] = {reference: f"oci-layout://{layout}@{digest}"}
        children[product] = child["manifest"]
    return contexts, children


def use_package_feed(dockerfile):
    """Let a Server profile recipe assemble from the `packagefeed` build context, whose NuGet.config names the sources."""
    recipe = dockerfile.read_text(encoding="utf-8")
    assemble = "RUN elsa-profile assemble "
    if recipe.count(assemble) != 2:
        raise ValueError("The Server profile recipe changed how it assembles its packages")
    dockerfile.write_text(recipe.replace(
        assemble, "RUN --mount=type=bind,from=packagefeed,source=.,target=/package-feed "
                  "elsa-profile assemble --nuget-config /package-feed/NuGet.config "), encoding="utf-8")


def stage_server(source, inputs, output, sdk_image):
    assembler = runpy.run_path(str(source / SERVER / "prepare.py"))
    versions = assembler["read_versions"](inputs / VERSIONS)
    roots = assembler["read_roots"](source / SERVER / "core/packages.txt", versions, source / SERVER / "packs")
    archives = {path.name.casefold() for path in (inputs / "server/feed").glob("*.nupkg")}
    for package, version in roots.values():
        if f"{package}.{version}.nupkg".casefold() not in archives:
            raise ValueError(f"Missing pinned Server Core package: {package} {version}")

    pinned_builder(source, sdk_image)

    context = shutil.copytree(source / SERVER / "core", output / "server")
    dockerfile = context / "Dockerfile"
    use_package_feed(dockerfile)
    recipe = dockerfile.read_text(encoding="utf-8")
    copy_locks = "COPY packages.lock.json nuplane.lock.json ./"
    if recipe.count(copy_locks) != 1:
        raise ValueError("Server Core recipe changed how it copies its lock files")
    recipe = recipe.replace(copy_locks,
                            "COPY --from=profilelocks /packages.lock.json /nuplane.lock.json ./")
    dockerfile.write_text(recipe, encoding="utf-8")
    feed = inputs / "server/feed"
    (feed / "NuGet.config").write_text(
        '<configuration><packageSources><clear />'
        '<add key="Pinned package run" value="/package-feed" />'
        '</packageSources></configuration>\n', encoding="utf-8")
    return [{"id": package, "version": version} for package, version in roots.values()]


def bake_plan(pin, manifest_sha256, platform, contexts=None):
    contexts = contexts or {"server": {}, "studio": {}}
    labels = {"org.opencontainers.image.revision": pin["source_sha"],
              "io.elsaworkflows.package-run": pin["package_run_id"],
              "io.elsaworkflows.package-manifest-sha256": manifest_sha256}
    server = {
        "context": "server",
        "platforms": [platform],
        "args": {"FOUNDATION_IMAGE": pin["server_foundation"], "PROFILE_BUILDER_IMAGE": "profilebuilder"},
        "contexts": {"profilebuilder": "target:server-builder", "packagefeed": "./inputs/server/feed",
                     **contexts["server"]},
        "network": "none",
        "attest": NO_ATTESTATIONS,
    }
    return {
        "group": {"default": {"targets": ["server-locks", "server", "studio"]}},
        "target": {
            "server-builder": {
                "context": "source",
                "dockerfile": str(SERVER / "core-builder.Dockerfile"),
                "platforms": [platform],
                "args": {"FOUNDATION_IMAGE": pin["server_foundation"]},
                "contexts": {"versions": "./inputs/server", **contexts["server"]},
                "attest": NO_ATTESTATIONS,
            },
            "server-locks": {**server, "target": "locks", "output": ["type=local,dest=server-locks"]},
            "server": {**server, "contexts": {**server["contexts"], "profilelocks": "target:server-locks"},
                       "labels": labels, "output": ["type=oci,dest=server.oci.tar"]},
            "studio": {
                "context": "studio",
                "platforms": [platform],
                "args": {"FOUNDATION_IMAGE": pin["studio_foundation"], "STUDIO_VERSION": pin["studio_version"]},
                **({"contexts": contexts["studio"]} if contexts["studio"] else {}),
                "network": "none",
                "attest": NO_ATTESTATIONS,
                "labels": labels,
                "output": ["type=oci,dest=studio.oci.tar"],
            },
        },
    }


def plan(repo, manifest, sha256, output, platform, layouts=None):
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    with tempfile.TemporaryDirectory(prefix=".core-pair-", dir=output.parent) as temp:
        stage = Path(temp) / "plan"
        inputs = stage / "inputs"
        pin = package_inputs(manifest, sha256, inputs)
        source = stage / "source"
        export_source(repo, pin["source_sha"], source)
        server_roots = stage_server(source, inputs, stage, pin["server_builder_sdk"])
        subprocess.run(
            [sys.executable, source / STUDIO / "essentials/prepare.py", inputs / "studio",
             "--profile-source", source / STUDIO / "core", "--version", pin["studio_version"],
             "--output", stage / "studio"], check=True,
        )
        contexts, foundation_children = foundation_contexts(layouts, pin, platform) if layouts else (None, None)
        write_json(stage / "bake.json", bake_plan(pin, sha256, platform, contexts))
        inventory = {path.relative_to(stage).as_posix(): file_digest(path)
                     for path in sorted(stage.rglob("*"))
                     if path.is_file()}
        studio_lock = json.loads((stage / "studio/profile/nuplane.lock.json").read_text(encoding="utf-8"))
        write_json(stage / "provenance.json", {
            "profile": "core",
            "source_sha": pin["source_sha"],
            "package_run_id": pin["package_run_id"],
            "package_manifest_sha256": sha256,
            "platform": platform,
            "foundation_images": {"server": pin["server_foundation"], "studio": pin["studio_foundation"]},
            **({"foundation_children": foundation_children} if foundation_children else {}),
            "server_builder_sdk": pin["server_builder_sdk"],
            "server_package_roots": server_roots,
            "studio_package_lock": studio_lock["packages"],
            "build_input_sha256": inventory,
        })
        stage.rename(output)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--manifest", type=Path, required=True)
    parser.add_argument("--manifest-sha256", required=True)
    parser.add_argument("--platform", choices=PLATFORMS, required=True)
    parser.add_argument("--output", type=Path, required=True, help="new directory for the local build plan")
    parser.add_argument("--foundation-layouts", type=Path,
                        help="directory with server/ and studio/ OCI layouts holding the pinned Foundations")
    args = parser.parse_args()
    try:
        plan(ROOT, args.manifest, args.manifest_sha256, args.output, args.platform, args.foundation_layouts)
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Core pair plan failed: {error}\n")


if __name__ == "__main__":
    main()
