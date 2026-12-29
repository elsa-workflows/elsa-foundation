#!/usr/bin/env python3
"""Publish the files a release manifest names, without rebuilding any (spec 150 GA-003, GA-005). The preview step
publishes only images, and takes the images.json of the Release images workflow instead of a manifest.

Every step first asks the destination what it already holds. The same content is skipped and other content is refused,
so a stopped promotion is resumed by running it again with the same manifest.
"""
import argparse
from graphlib import TopologicalSorter
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
from xml.etree import ElementTree
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "versioning/package-evidence"))
from studio_archives import check, nuget_payload
from studio_nuget_feed import fetch, read_json
from studio_publish_npm import check_tag, observed


class NuGetFeed:
    def __init__(self, index, key_variable):
        self.index, self.key_variable = index, key_variable
        self.content = None

    def get(self, row, wait=False):
        """The served package's bytes, or None. NuGet.org serves a package only minutes after its push, hence wait."""
        if self.content is None:
            self.content = next(r["@id"] for r in read_json(self.index)["resources"]
                                if r["@type"] == "PackageBaseAddress/3.0.0").rstrip("/")
        name, version = row["id"].lower(), row["version"].lower()
        with tempfile.TemporaryDirectory() as scratch:
            file = Path(scratch) / "package"
            found = fetch(f"{self.content}/{name}/{version}/{name}.{version}.nupkg", file, allow_missing=not wait)
            return file.read_bytes() if found else None

    def push(self, path):
        # A package pushed by a stopped run may not be served yet. Skipping it is safe: its content is compared once it is.
        subprocess.run(["dotnet", "nuget", "push", str(path), "--source", self.index,
                        "--api-key", os.environ[self.key_variable], "--skip-duplicate"], check=True)


class NpmRegistry:
    URL = "https://registry.npmjs.org/"

    def integrity(self, row):
        return observed(f"{row['id']}@{row['version']}", self.URL)

    def check_latest(self, row):
        check_tag(row["id"], "latest", row["version"], self.URL)


class ImageRegistry:
    def digest(self, repository, tag):
        result = subprocess.run(["skopeo", "inspect", "--raw", f"docker://docker.io/{repository}:{tag}"], capture_output=True)
        if result.returncode == 0:
            return "sha256:" + hashlib.sha256(result.stdout).hexdigest()
        error = result.stderr.decode(errors="replace")
        check("manifest unknown" in error, f"{repository}:{tag} could not be read: {error}")
        return None

    def copy(self, archive, repository, tag):
        subprocess.run(["skopeo", "copy", "--all", "--preserve-digests", f"oci-archive:{archive}",
                        f"docker://docker.io/{repository}:{tag}"], check=True)


def same_payload(served, path):
    """NuGet.org adds its signature to the archive, so compare everything but that."""
    return nuget_payload(io.BytesIO(served)) == nuget_payload(path)


def dependencies(path):
    with zipfile.ZipFile(path) as archive:
        nuspec, = [name for name in archive.namelist() if "/" not in name and name.endswith(".nuspec")]
        return {item.get("id").lower() for item in ElementTree.fromstring(archive.read(nuspec)).iterfind(".//{*}dependency")}


def dependency_order(rows, files):
    by_id = {row["id"].lower(): row for row in rows}
    graph = {name: dependencies(files / row["file"]) & by_id.keys() for name, row in by_id.items()}
    return [by_id[name] for name in TopologicalSorter(graph).static_order()]


def image_conflicts(entries, images):
    return [f"{entry['repository']}:{tag}" for entry in entries for tag in entry["tags"]
            if tag != "latest" and images.digest(entry["repository"], tag) not in (None, entry["digest"])]


def refuse(conflicts):
    check(not conflicts, "Already published with other content: " + ", ".join(conflicts))


def preflight(manifest, files, nuget_org, feedz, npm, images):
    """Refuse the whole release before the first write when a destination holds other content or a newer npm latest."""
    conflicts = []
    for row in manifest["nuget"]:
        name = f"{row['id']} {row['version']}"
        signed, mirrored = nuget_org.get(row), feedz.get(row)
        if signed is not None and not same_payload(signed, files / row["file"]):
            conflicts.append(f"{name} on NuGet.org")
        if mirrored is not None and mirrored != signed:
            conflicts.append(f"{name} on Feedz")
    conflicts += [f"{row['id']} {row['version']} on npm" for row in manifest["npm"]
                  if npm.integrity(row) not in (None, row["integrity"])]
    refuse(conflicts + image_conflicts(manifest["images"], images))
    for row in manifest["npm"]:
        npm.check_latest(row)


def promote_nuget(manifest, files, nuget_org, feedz):
    rows = dependency_order(manifest["nuget"], files)
    # Push everything before waiting, so NuGet.org validates the packages side by side.
    for row in rows:
        if nuget_org.get(row) is None:
            nuget_org.push(files / row["file"])
    for row in rows:
        name = f"{row['id']} {row['version']}"
        signed = nuget_org.get(row, wait=True)
        check(same_payload(signed, files / row["file"]), f"{name} on NuGet.org has other content")
        if feedz.get(row) is None:
            with tempfile.TemporaryDirectory() as scratch:
                copy = Path(scratch) / Path(row["file"]).name
                copy.write_bytes(signed)
                feedz.push(copy)
        check(feedz.get(row, wait=True) == signed, f"{name} on Feedz is not NuGet.org's archive")
        print(f"Published {name}", flush=True)


def promote_images(entries, files, images):
    targets = [(entry, tag) for entry in entries for tag in entry["tags"]]
    # latest moves only when every version tag is in place.
    for entry, tag in sorted(targets, key=lambda target: target[1] == "latest"):
        repository, digest = entry["repository"], entry["digest"]
        current = images.digest(repository, tag)
        if current != digest:
            check(current is None or tag == "latest", f"{repository}:{tag} already names {current}")
            images.copy(files / entry["file"], repository, tag)
            check(images.digest(repository, tag) == digest, f"{repository}:{tag} does not name {digest} after the copy")
        print(f"Published {repository}:{tag} {digest}", flush=True)


def promote_preview(rows, files, images):
    entries = [{**row, "file": row["archive"]} for row in rows]
    check(all("-" in tag for entry in entries for tag in entry["tags"]), "A preview publishes only prerelease tags")
    refuse(image_conflicts(entries, images))
    promote_images(entries, files, images)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("step", choices=["preflight", "nuget", "images", "preview"])
    parser.add_argument("manifest", type=Path)
    parser.add_argument("files", type=Path)
    args = parser.parse_args()
    release = json.loads(args.manifest.read_bytes())
    nuget_org = NuGetFeed("https://api.nuget.org/v3/index.json", "NUGET_API_KEY")
    feedz = NuGetFeed("https://f.feedz.io/elsa-workflows/elsa-4/nuget/index.json", "FEEDZ_API_KEY")
    if args.step == "preflight":
        preflight(release, args.files, nuget_org, feedz, NpmRegistry(), ImageRegistry())
    elif args.step == "nuget":
        promote_nuget(release, args.files, nuget_org, feedz)
    elif args.step == "images":
        promote_images(release["images"], args.files, ImageRegistry())
    else:
        promote_preview(release, args.files, ImageRegistry())
