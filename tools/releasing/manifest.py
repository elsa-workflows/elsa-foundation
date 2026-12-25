#!/usr/bin/env python3
"""Write the release manifest: every file and image a release consists of, by digest (spec 150 GA-004).

The input directory holds the qualified producers' artifacts, unpacked:
  foundation/   the Packages candidate run's artifact
  studio/       the Studio Packages run's signed release
  images/       images.json and one multi-platform OCI archive per image

The same files always give the same manifest, so its SHA-256 identifies the release the owner approves.
"""
import argparse
import hashlib
import json
from pathlib import Path
import tarfile


def check(condition, message):
    if not condition:
        raise ValueError(message)


def read(path):
    return json.loads(path.read_bytes())


def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def packages(root, directory, pattern, subjects):
    """The rows of a producer's signed receipt, after checking that they are exactly the files beside it."""
    folder = root / directory
    rows = read(root / subjects)
    check(sorted(row["name"] for row in rows) == sorted(path.name for path in folder.glob(pattern)),
          f"{directory} does not hold exactly the files {subjects} names")
    for row in rows:
        check(sha256(folder / row["name"]) == row["sha256"], f"{row['name']} differs from {subjects}")
        check("-" not in row["version"], f"{row['id']} {row['version']} is a prerelease")
    return [{"id": row["id"], "version": row["version"], "file": f"{directory}/{row['name']}", "sha256": row["sha256"]}
            | {key: row[key] for key in ("sbom_sha256", "integrity") if key in row} for row in rows]


def image(root, entry, release):
    with tarfile.open(root / "images" / entry["archive"]) as archive:
        descriptors = json.load(archive.extractfile("index.json"))["manifests"]
    check([descriptor["digest"] for descriptor in descriptors] == [entry["digest"]],
          f"{entry['archive']} does not hold exactly {entry['digest']}")
    check(release in entry["tags"], f"{entry['archive']} is tagged {', '.join(entry['tags'])}, not {release}")
    return {"repository": entry["repository"], "tags": entry["tags"], "digest": entry["digest"], "file": f"images/{entry['archive']}"}


def build(root, release, runs):
    plan = read(root / "foundation/plan.json")
    studio = read(root / "studio/nuget/studio-package-build.json")
    check(plan["mode"] == "candidate", "The Packages run is not a release candidate")
    check(studio["commit"] == plan["commit"], f"Studio was built from {studio['commit']}, the packages from {plan['commit']}")
    check(studio["version"] == release, f"Studio was built as {studio['version']}, not {release}")

    nuget = (packages(root, "foundation/nuget", "*.nupkg", "foundation/sboms/subjects.json")
             + packages(root, "studio/nuget", "*.nupkg", "studio/nuget/nuget-subjects.json"))
    ids = [row["id"].lower() for row in nuget]
    check(len(ids) == len(set(ids)), "Two NuGet packages share an id")
    return {
        "schema_version": 1,
        "release": release,
        "commit": plan["commit"],
        "publish_state": plan["state_commit"],
        "producer_runs": runs,
        "nuget": sorted(nuget, key=lambda row: row["id"].lower()),
        "npm": packages(root, "studio/npm", "*.tgz", "studio/npm/npm-subjects.json"),
        # The order is the producer's: a base image comes before the images built on it.
        "images": [image(root, entry, release) for entry in read(root / "images/images.json")],
    }


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("directory", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--release", required=True, help="the product version, such as 4.0.0")
    for producer in ("packages", "studio", "images"):
        parser.add_argument(f"--{producer}-run", required=True)
    args = parser.parse_args()
    manifest = build(args.directory, args.release,
                     {"packages": args.packages_run, "studio": args.studio_run, "images": args.images_run})
    args.output.write_text(json.dumps(manifest, indent=2) + "\n")
    print(sha256(args.output))
