#!/usr/bin/env python3
"""Read, verify and join single-platform OCI image archives without a registry.

Buildx writes one OCI archive per native build. `merge` joins one archive per
platform into a layout whose index pins every child manifest by digest, and
`archive` writes that layout as a deterministic tar. Every blob is checked
against its content address before it is used.

  oci_layout.py describe IMAGE.oci.tar
  oci_layout.py merge --output DIR AMD64.oci.tar ARM64.oci.tar
  oci_layout.py verify DIR sha256:INDEX
  oci_layout.py archive DIR OUTPUT.oci.tar
  oci_layout.py loadable [--tag TAG] IMAGE.oci.tar OUTPUT.tar

`loadable` copies a single-platform archive and adds the Docker manifest.json
that `docker save` writes beside the OCI layout. The classic image store's
`docker load` needs that file; the containerd store reads the layout.
"""

import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import sys
import tarfile
import tempfile


DIGEST = re.compile(r"sha256:([0-9a-f]{64})\Z")
INDEX_TYPE = "application/vnd.oci.image.index.v1+json"
MANIFEST_TYPES = ("application/vnd.oci.image.manifest.v1+json",
                  "application/vnd.docker.distribution.manifest.v2+json")
LAYOUT_VERSION = {"imageLayoutVersion": "1.0.0"}
PLATFORMS = ("linux/amd64", "linux/arm64")


def sha256_file(path):
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(",", ":")).encode("utf-8")


def blob_path(layout, digest):
    match = DIGEST.fullmatch(digest or "")
    if not match:
        raise ValueError(f"Not a SHA-256 digest: {digest!r}")
    return layout / "blobs" / "sha256" / match.group(1)


def read_blob(layout, descriptor):
    path = blob_path(layout, descriptor.get("digest"))
    if not path.is_file():
        raise ValueError(f"Missing blob {descriptor.get('digest')}")
    content = path.read_bytes()
    if "sha256:" + hashlib.sha256(content).hexdigest() != descriptor["digest"]:
        raise ValueError(f"Blob does not match its digest: {descriptor['digest']}")
    if descriptor.get("size") != len(content):
        raise ValueError(f"Blob size differs from its descriptor: {descriptor['digest']}")
    return content


def unpack(archive, destination):
    """Extract an OCI archive, refusing anything but plain files and directories inside it."""
    with tarfile.open(archive) as source:
        for entry in source:
            path = PurePosixPath(entry.name)
            if path.is_absolute() or ".." in path.parts:
                raise ValueError(f"Unsafe archive path: {entry.name}")
            if entry.isdir():
                continue
            if not entry.isfile():
                raise ValueError(f"Unsupported archive entry: {entry.name}")
            target = destination.joinpath(*path.parts)
            target.parent.mkdir(parents=True, exist_ok=True)
            with source.extractfile(entry) as contents, target.open("wb") as stream:
                shutil.copyfileobj(contents, stream)
    check_layout(destination)
    return destination


def check_layout(layout):
    marker = layout / "oci-layout"
    if not marker.is_file() or json.loads(marker.read_bytes()) != LAYOUT_VERSION:
        raise ValueError(f"Not an OCI image layout: {layout}")
    blobs = layout / "blobs" / "sha256"
    for path in blobs.iterdir() if blobs.is_dir() else ():
        if not re.fullmatch(r"[0-9a-f]{64}", path.name) or not path.is_file():
            raise ValueError(f"Unexpected blob entry: {path.name}")
        if sha256_file(path) != path.name:
            raise ValueError(f"Blob does not match its digest: sha256:{path.name}")


def image_record(layout, descriptor):
    """Describe one image manifest and check that its config and layers are present."""
    if descriptor.get("mediaType") not in MANIFEST_TYPES:
        raise ValueError(f"Expected an image manifest, found {descriptor.get('mediaType')}")
    manifest = json.loads(read_blob(layout, descriptor))
    if manifest.get("schemaVersion") != 2:
        raise ValueError(f"Unexpected manifest schema in {descriptor['digest']}")
    config = json.loads(read_blob(layout, manifest["config"]))
    platform = f"{config.get('os')}/{config.get('architecture')}"
    declared = descriptor.get("platform")
    if declared and f"{declared.get('os')}/{declared.get('architecture')}" != platform:
        raise ValueError(f"Descriptor platform differs from the image config in {descriptor['digest']}")
    layers = []
    for layer in manifest.get("layers", []):
        path = blob_path(layout, layer.get("digest"))
        if not path.is_file() or path.stat().st_size != layer.get("size"):
            raise ValueError(f"Missing or truncated layer {layer.get('digest')}")
        layers.append(layer["digest"])
    record = {
        "manifest": descriptor["digest"],
        "mediaType": descriptor["mediaType"],
        "size": descriptor["size"],
        "config": manifest["config"]["digest"],
        "platform": platform,
        "layers": layers,
        "labels": dict(sorted(((config.get("config") or {}).get("Labels") or {}).items())),
    }
    if config.get("variant"):
        record["variant"] = config["variant"]
    return record


def is_attestation(descriptor):
    return (descriptor.get("annotations") or {}).get("vnd.docker.reference.type") == "attestation-manifest"


def attestation_predicates(layout, descriptor, image_digest):
    """The predicate types Buildx attached to IMAGE_DIGEST in one attestation manifest."""
    if descriptor["annotations"].get("vnd.docker.reference.digest") != image_digest:
        raise ValueError(f"Attestation {descriptor.get('digest')} does not describe {image_digest}")
    manifest = json.loads(read_blob(layout, descriptor))
    for blob in (manifest["config"], *manifest["layers"]):
        read_blob(layout, blob)
    return sorted(layer["annotations"]["in-toto.io/predicate-type"] for layer in manifest["layers"])


def single_image(layout):
    """The one image a single-platform Buildx export holds, with the attestations Buildx wrote for it."""
    index = json.loads((layout / "index.json").read_bytes())
    manifests = index.get("manifests", [])
    if len(manifests) == 1 and manifests[0].get("mediaType") == INDEX_TYPE:
        index = json.loads(read_blob(layout, manifests[0]))
        manifests = index.get("manifests", [])
    images = [descriptor for descriptor in manifests if not is_attestation(descriptor)]
    if index.get("schemaVersion") != 2 or len(images) != 1:
        raise ValueError("Expected exactly one image in a single-platform OCI archive")
    record = image_record(layout, images[0])
    attestations = [descriptor for descriptor in manifests if is_attestation(descriptor)]
    if attestations:
        record["attestations"] = attestations
        record["predicates"] = [predicate for descriptor in attestations
                                for predicate in attestation_predicates(layout, descriptor, record["manifest"])]
    return record


def describe(archive):
    with tempfile.TemporaryDirectory(prefix="oci-describe-") as temporary:
        record = single_image(unpack(archive, Path(temporary)))
    record["archiveSha256"] = sha256_file(archive)
    return record


def merge(archives, output, platforms=PLATFORMS, ref_name=None):
    """Join single-platform archives into one layout whose index lists each platform once."""
    if output.exists():
        raise ValueError(f"Output already exists: {output}")
    children = {}
    with tempfile.TemporaryDirectory(prefix="oci-merge-") as temporary:
        stage = Path(temporary) / "layout"
        blobs = stage / "blobs" / "sha256"
        blobs.mkdir(parents=True)
        for number, archive in enumerate(archives):
            layout = unpack(archive, Path(temporary) / f"source-{number}")
            record = single_image(layout)
            if record["platform"] in children:
                raise ValueError(f"Two archives provide {record['platform']}")
            children[record["platform"]] = record
            for blob in (layout / "blobs" / "sha256").iterdir():
                target = blobs / blob.name
                if not target.exists():
                    shutil.copyfile(blob, target)
        if sorted(children) != sorted(platforms):
            raise ValueError(f"Expected platforms {sorted(platforms)}, found {sorted(children)}")
        if len({record["manifest"] for record in children.values()}) != len(children):
            raise ValueError("Each platform must have its own image manifest")
        entries = []
        for platform in sorted(children):
            record = children[platform]
            os_name, architecture = platform.split("/")
            descriptor_platform = {"architecture": architecture, "os": os_name}
            if "variant" in record:
                descriptor_platform["variant"] = record["variant"]
            entries.append({"mediaType": record["mediaType"], "digest": record["manifest"],
                            "size": record["size"], "platform": descriptor_platform})
        entries += [descriptor for platform in sorted(children)
                    for descriptor in children[platform].get("attestations", [])]
        index = canonical({"schemaVersion": 2, "mediaType": INDEX_TYPE, "manifests": entries})
        index_digest = "sha256:" + hashlib.sha256(index).hexdigest()
        blob_path(stage, index_digest).write_bytes(index)
        top = {"mediaType": INDEX_TYPE, "digest": index_digest, "size": len(index)}
        if ref_name:
            top["annotations"] = {"org.opencontainers.image.ref.name": ref_name}
        (stage / "index.json").write_bytes(canonical({"schemaVersion": 2, "mediaType": INDEX_TYPE,
                                                       "manifests": [top]}))
        (stage / "oci-layout").write_bytes(canonical(LAYOUT_VERSION))
        place(stage, output)
    return {"index": index_digest, "children": children}


def place(stage, output, move=None):
    """Move the finished STAGE to OUTPUT whole.

    The move lands beside OUTPUT first, so a copy across devices that fails leaves no OUTPUT behind.
    """
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".place-", dir=output.parent) as temporary:
        beside = Path(temporary) / output.name
        (move or shutil.move)(str(stage), str(beside))
        beside.rename(output)


def verify(layout, index_digest, platforms=PLATFORMS):
    """Check that a layout holds the pinned index and every child it names, and return the children."""
    check_layout(layout)
    path = blob_path(layout, index_digest)
    if not path.is_file():
        raise ValueError(f"Layout does not hold the pinned index {index_digest}")
    index = json.loads(path.read_bytes())
    if index.get("mediaType") != INDEX_TYPE or index.get("schemaVersion") != 2:
        raise ValueError(f"{index_digest} is not an OCI image index")
    manifests = index.get("manifests", [])
    children = {}
    for descriptor in manifests:
        if is_attestation(descriptor):
            continue
        record = image_record(layout, descriptor)
        if record["platform"] in children:
            raise ValueError(f"{index_digest} lists {record['platform']} twice")
        children[record["platform"]] = record
    if sorted(children) != sorted(platforms):
        raise ValueError(f"{index_digest} covers {sorted(children)}, expected {sorted(platforms)}")
    images = {record["manifest"] for record in children.values()}
    for descriptor in filter(is_attestation, manifests):
        image = descriptor["annotations"].get("vnd.docker.reference.digest")
        if image not in images:
            raise ValueError(f"Attestation {descriptor.get('digest')} describes no image in {index_digest}")
        attestation_predicates(layout, descriptor, image)
    return children


def archive(layout, output):
    """Write a layout as a tar whose bytes depend only on the layout's contents."""
    check_layout(layout)
    files = sorted(path for path in layout.rglob("*") if path.is_file())
    with tarfile.open(output, "w", format=tarfile.PAX_FORMAT) as target:
        for directory in sorted({parent for path in files for parent in path.relative_to(layout).parents
                                 if parent != Path(".")}):
            entry = tarfile.TarInfo(directory.as_posix())
            entry.type, entry.mode, entry.mtime = tarfile.DIRTYPE, 0o755, 0
            target.addfile(entry)
        for path in files:
            entry = tarfile.TarInfo(path.relative_to(layout).as_posix())
            entry.size, entry.mode, entry.mtime = path.stat().st_size, 0o644, 0
            with path.open("rb") as stream:
                target.addfile(entry, stream)
    return sha256_file(output)


def loadable(source, output, tag=None):
    """Write SOURCE, a single-platform OCI archive, as a new tar that `docker load` reads on every image store.

    The new tar holds the same oci-layout, index.json and blobs plus a Docker manifest.json naming the image's config
    and layers, as `docker save` writes it. SOURCE is only read. Returns the image record and the new tar's SHA-256.
    """
    if output.exists():
        raise ValueError(f"Output already exists: {output}")
    with tempfile.TemporaryDirectory(prefix="oci-loadable-") as temporary:
        layout = unpack(source, Path(temporary) / "layout")
        if (layout / "manifest.json").exists():
            raise ValueError("The OCI archive already carries a manifest.json")
        record = single_image(layout)
        (layout / "manifest.json").write_bytes(canonical([{
            "Config": blob_path(Path(), record["config"]).as_posix(),
            "RepoTags": [tag] if tag else [],
            "Layers": [blob_path(Path(), layer).as_posix() for layer in record["layers"]],
        }]))
        stage = Path(temporary) / "loadable.tar"
        digest = archive(layout, stage)
        place(stage, output)
    return {"image": record, "loadableSha256": digest}


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    command = commands.add_parser("describe", help="describe the one image in a single-platform OCI archive")
    command.add_argument("archive", type=Path)
    command = commands.add_parser("merge", help="join one single-platform OCI archive per platform")
    command.add_argument("--output", type=Path, required=True, help="new OCI layout directory")
    command.add_argument("--ref-name", help="org.opencontainers.image.ref.name for the joined index")
    command.add_argument("archives", type=Path, nargs="+")
    command = commands.add_parser("verify", help="check a layout's pinned index and its children")
    command.add_argument("layout", type=Path)
    command.add_argument("index")
    command = commands.add_parser("archive", help="write a layout as a deterministic tar")
    command.add_argument("layout", type=Path)
    command.add_argument("output", type=Path)
    command = commands.add_parser("loadable", help="copy a single-platform archive with a Docker manifest.json")
    command.add_argument("--tag", help="repository tag the loaded image gets")
    command.add_argument("archive", type=Path)
    command.add_argument("output", type=Path)
    args = parser.parse_args()
    try:
        if args.command == "describe":
            result = describe(args.archive)
        elif args.command == "merge":
            result = merge(args.archives, args.output, ref_name=args.ref_name)
        elif args.command == "verify":
            result = {"index": args.index, "children": verify(args.layout, args.index)}
        elif args.command == "loadable":
            result = loadable(args.archive, args.output, args.tag)
        else:
            result = {"archiveSha256": archive(args.layout, args.output)}
    except (OSError, ValueError, KeyError, TypeError, tarfile.TarError, json.JSONDecodeError) as error:
        parser.exit(1, f"OCI layout {args.command} failed: {error}\n")
    print(json.dumps(result, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
