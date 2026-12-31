#!/usr/bin/env python3
"""Build the images of a release candidate or a preview as files, from its packages. Nothing is pulled from or pushed to our registries.

  build  one platform: an OCI archive per image, with its SBOM and provenance
  join   both platforms: one archive per image and images.json, which tools/releasing reads

The packages are the artifacts of its runs, unpacked: elsa-foundation-nuget-packages of Packages and
studio-signed-release of Studio Packages.
"""

import argparse
import base64
import gzip
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

import oci_layout
from server_recipe import LOCK, ROOT, package_source_config, prepare_context, published


# Each image and the one it is built on. A base comes first, so that promotion publishes it first.
IMAGES = {"elsa-foundation-host": None, "elsa-studio-foundation": None,
          "elsa-essentials-host": "elsa-foundation-host", "elsa-studio": "elsa-studio-foundation"}
RECORD = "release.json"


def read(path):
    return json.loads(path.read_text(encoding="utf-8"))


def prepare(packages, studio, inputs):
    """Write the build contexts and return the release version and commit."""
    source = read(studio / "nuget/studio-package-build.json")
    plan = read(packages / "plan.json")
    commit = plan["commit"]
    if plan["mode"] not in ("candidate", "publish", "preview-fix"):
        raise ValueError(f"The Packages run built neither a release candidate nor a preview, but a {plan['mode']}")
    if source["commit"] != commit:
        raise ValueError(f"Studio was built from {source['commit']}, the packages from {commit}")

    feed = shutil.copytree(packages / "nuget", inputs / "feed")
    supplied = [row["id"] for row in read(packages / "sboms/subjects.json")]
    # The Foundation image restores inside its build, and Rivetline outside.
    package_source_config(ROOT, feed / "NuGet.config", "/package-feed", supplied)
    package_source_config(ROOT, inputs / "NuGet.config", feed, supplied)
    subprocess.run([sys.executable, ROOT / "studio/docker/profiles/essentials/prepare.py", studio / "nuget",
                    "--version", source["version"], "--output", inputs / "studio"], check=True)
    return source["version"], commit


def build(args):
    output = args.output.resolve()
    output.mkdir()
    inputs = output / "inputs"
    inputs.mkdir()
    version, commit = prepare(args.packages, args.studio, inputs)
    versions = args.packages / "package-versions.props"
    environment = os.environ | {
        "PLATFORM": args.platform, "VERSION": version, "COMMIT": commit, "INPUTS": str(inputs),
        "OUTPUT": str(output), "SDK_IMAGE": args.sdk_image, "ASPNET_IMAGE": args.aspnet_image,
        "PACKAGE_VERSIONS": base64.b64encode(gzip.compress(versions.read_bytes(), mtime=0)).decode("ascii")}

    def bake(target):
        subprocess.run(["docker", "buildx", "bake", "--file", Path(__file__).with_name("release-images.hcl"),
                        "--allow", f"fs={output}", "--progress", "plain", *args.bake_argument, target],
                       cwd=ROOT, env=environment, check=True)

    bake("foundation")
    with published(f"elsaworkflows/elsa-foundation-host:{version}") as foundation:
        prepare_context(ROOT, "essentials", foundation, args.platform, versions, inputs / "NuGet.config", inputs / "server")
    bake("default")
    (output / RECORD).write_text(json.dumps(
        {"version": version, "commit": commit, "packages": read(inputs / "server" / LOCK)}), encoding="utf-8")


def join(args):
    releases = [read(platform / RECORD) for platform in args.platforms]
    if any(release != releases[0] for release in releases):
        raise ValueError("The platforms were built from different versions, commits or packages")
    version = releases[0]["version"]
    args.output.mkdir()
    layers, rows = {}, []
    for name, base in IMAGES.items():
        archive = f"{name}.oci.tar"
        with tempfile.TemporaryDirectory(dir=args.output) as temporary:
            layout = Path(temporary) / "layout"
            joined = oci_layout.merge([platform / archive for platform in args.platforms], layout)
            oci_layout.archive(layout, args.output / archive)
        for platform, image in joined["children"].items():
            predicates = image.get("predicates", [])
            for required in ("https://slsa.dev/provenance/", "https://spdx.dev/Document"):
                if not any(predicate.startswith(required) for predicate in predicates):
                    raise ValueError(f"{name} for {platform} has no {required} attestation")
            layers[name, platform] = image["layers"]
            below = layers[base, platform] if base else []
            if image["layers"][:len(below)] != below:
                raise ValueError(f"{name} for {platform} is not built on this {base}")
        tags = [version] if "-" in version else [version, "latest"]
        rows.append({"repository": f"elsaworkflows/{name}", "tags": tags, "archive": archive, "digest": joined["index"]})
    (args.output / "images.json").write_text(json.dumps(rows, indent=2) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    command = commands.add_parser("build")
    command.add_argument("--packages", type=Path, required=True)
    command.add_argument("--studio", type=Path, required=True)
    command.add_argument("--platform", choices=oci_layout.PLATFORMS, required=True)
    command.add_argument("--sdk-image", required=True, help="the .NET SDK image, by digest")
    command.add_argument("--aspnet-image", required=True, help="the ASP.NET runtime image, by digest")
    command.add_argument("--bake-argument", action="append", default=[], help="passed on to docker buildx bake")
    command.add_argument("--output", type=Path, required=True)
    command.set_defaults(run=build)
    command = commands.add_parser("join")
    command.add_argument("--output", type=Path, required=True)
    command.add_argument("platforms", type=Path, nargs="+", help="the output of build, one per platform")
    command.set_defaults(run=join)
    args = parser.parse_args()
    args.run(args)


if __name__ == "__main__":
    main()
