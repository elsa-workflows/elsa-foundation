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

import core_package_run
import oci_layout
from plan_core_pair import ROOT, SERVER, STUDIO, use_package_feed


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
    if plan["mode"] not in ("candidate", "publish"):
        raise ValueError(f"The Packages run built neither a release candidate nor a preview, but a {plan['mode']}")
    if source["commit"] != commit:
        raise ValueError(f"Studio was built from {source['commit']}, the packages from {commit}")

    (inputs / "versions").mkdir()
    shutil.copy(packages / "package-versions.props", inputs / "versions")
    feed = shutil.copytree(packages / "nuget", inputs / "feed")
    assembler = core_package_run.load_assembler(ROOT / SERVER / "prepare.py")
    assembler.TOOL_DIRECTORY = ROOT
    core_package_run.package_source_config(assembler, feed / "NuGet.config", "/package-feed", {
        row["id"].casefold() for row in read(packages / "sboms/subjects.json")})
    use_package_feed(shutil.copytree(ROOT / SERVER / "essentials", inputs / "server") / "Dockerfile")
    subprocess.run([sys.executable, ROOT / STUDIO / "essentials/prepare.py", studio / "nuget",
                    "--version", source["version"], "--output", inputs / "studio"], check=True)
    return source["version"], commit


def build(args):
    args.output.mkdir()
    inputs = args.output / "inputs"
    inputs.mkdir()
    version, commit = prepare(args.packages, args.studio, inputs)
    versions = (inputs / "versions/package-versions.props").read_bytes()
    environment = os.environ | {
        "PLATFORM": args.platform, "VERSION": version, "COMMIT": commit, "INPUTS": str(inputs.resolve()),
        "OUTPUT": str(args.output.resolve()), "SDK_IMAGE": args.sdk_image, "ASPNET_IMAGE": args.aspnet_image,
        "PACKAGE_VERSIONS": base64.b64encode(gzip.compress(versions, mtime=0)).decode("ascii")}
    for target in ("locks", "default"):
        subprocess.run(["docker", "buildx", "bake", "--file", Path(__file__).with_name("release-images.hcl"),
                        "--allow", f"fs={args.output.resolve()}", "--progress", "plain", *args.bake_argument, target],
                       cwd=ROOT, env=environment, check=True)
    (args.output / RECORD).write_text(json.dumps({"version": version, "commit": commit, "locks": {
        name: read(inputs / "server" / name) for name in core_package_run.LOCKS}}), encoding="utf-8")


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
