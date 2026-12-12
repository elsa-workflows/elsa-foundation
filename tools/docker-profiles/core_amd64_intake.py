#!/usr/bin/env python3
"""Verify producer OCI bytes; optionally load only the native children for the independent browser witness."""
import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tempfile

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--tools", type=Path, required=True, help="Reviewed repository tools/docker-profiles directory")
parser.add_argument("--artifact", type=Path, required=True, help="Extracted, authenticated producer pair artifact")
parser.add_argument("--source", required=True)
parser.add_argument("--package-run", required=True)
parser.add_argument("--manifest-sha256", required=True)
parser.add_argument("--pair-sha256", required=True, help="Independent pin of the trusted core-pair.json")
parser.add_argument("--server-index", required=True)
parser.add_argument("--studio-index", required=True)
parser.add_argument("--platform", choices=("linux/amd64", "linux/arm64"), required=True)
parser.add_argument("--output", type=Path, required=True)
parser.add_argument("--load-native", action="store_true", help="Load and verify only the selected native children")
args = parser.parse_args()
sys.dont_write_bytecode = True
sys.path.insert(0, str(args.tools.resolve()))
import core_pair
import oci_layout

root = args.artifact.resolve()

def require(condition, message):
    if not condition:
        raise ValueError(message)

def docker(*command):
    return subprocess.check_output(["docker", *command], text=True).strip()

def read(path):
    return json.loads(path.read_text())

def canonical_text(package):
    return f"{package['id']} {package['version']}"

def package_map(lock):
    entries = {f"{p['id']}.{p['version']}.nupkg".casefold(): p for p in lock["packages"]}
    require(len(entries) == len(lock["packages"]), "Duplicate package in lock")
    return entries

def verify_installed(product, tag, image, producer_lock):
    if product == "server":
        desired_path, lock_path, package_dir = "/app/profile-desired.json", "/app/nuplane.lock.json", "/app/profile-packages"
    else:
        desired_path, lock_path, package_dir = "/studio-profile/desired.json", "/studio-profile/nuplane.lock.json", "/studio-profile/packages"
    def action(program, *argv):
        return docker("run", "--rm", "--pull", "never", "--network", "none", "--platform",
                      args.platform, "--entrypoint", program, tag, *argv)
    desired = json.loads(action("/bin/cat", desired_path))
    actual_lock = json.loads(action("/bin/cat", lock_path))
    expected = package_map(producer_lock)
    actual = package_map(actual_lock)
    require(actual == expected, f"{product} embedded lock differs from the producer lock")
    require(set(package_map(desired)) <= set(actual), f"{product} desired package missing from lock")
    hashes = {}
    for line in action("/bin/sh", "-c", f"sha512sum {package_dir}/*.nupkg").splitlines():
        content, path = line.split()
        hashes[Path(path).name.casefold()] = "sha512:" + base64.b64encode(bytes.fromhex(content)).decode()
    require(set(hashes) == set(actual), f"{product} baked package set differs from lock")
    require(all(p["hash"] == hashes[name] for name, p in actual.items()), f"{product} baked package hash differs")
    for kind, value in (("desired", desired), ("lock", actual_lock), ("package-hashes", hashes)):
        (args.output / f"{product}-{kind}.json").write_text(json.dumps(value, indent=2) + "\n")
    return len(hashes)

def run(owned_aliases):
    manifest_path = root / "package-run-manifest.json"
    pair_path = root / "core-pair.json"
    require(oci_layout.sha256_file(pair_path) == args.pair_sha256, "core-pair.json differs from its independent pin")
    require(oci_layout.sha256_file(manifest_path) == args.manifest_sha256, "Package manifest differs from its independent pin")
    pair, pin = read(pair_path), read(manifest_path)
    for record in (pair, pin):
        require((record["source_sha"], record["package_run_id"]) == (args.source, args.package_run),
                "Artifact source or package run does not match the independent pin")
    require(pair["schemaVersion"] == 1 and pair["profile"] == "core", "Expected Core pair receipt schema 1")
    require(pair["package_manifest_sha256"] == args.manifest_sha256 and pair["studio_version"] == pin["studio_version"],
            "Pair receipt does not bind the exact package manifest/version")
    require(set(pair["products"]) == {"server", "studio"}, "Expected one Server and one Studio product")
    arch = args.platform.split("/")[1]
    if args.load_native:
        observed_daemon = docker("info", "--format", "{{.OSType}}/{{.Architecture}}")
        names = {"x86_64", "amd64"} if arch == "amd64" else {"aarch64", "arm64"}
        require(observed_daemon in {"linux/" + name for name in names},
                f"Native daemon required for {args.platform}; observed {observed_daemon}")
    else:
        observed_daemon = None

    args.output.mkdir()
    tag_suffix = secrets.token_hex(5)
    result = {"source": args.source, "packageRun": args.package_run, "platform": args.platform,
              "packageManifestSha256": args.manifest_sha256, "corePairSha256": args.pair_sha256,
              "nativeDaemon": observed_daemon, "products": {}}
    normalized = {"core_pair_sha256": args.pair_sha256, "source_sha": args.source, "package_run_id": args.package_run,
                  "package_manifest_sha256": args.manifest_sha256, "package_manifest": str(manifest_path),
                  "platform": args.platform, "images": {}}
    for product, expected_index in (("server", args.server_index), ("studio", args.studio_index)):
        prod = pair["products"][product]
        require(prod["index"] == expected_index, f"{product} index differs from its independent pin")
        require(prod["foundation"] == pin[core_pair.PRODUCTS[product]], f"{product} foundation pin mismatch")
        require(prod["archive"] == f"core-{product}.oci.tar", f"Unexpected {product} archive name")
        archive = root / prod["archive"]
        require(oci_layout.sha256_file(archive) == prod["archiveSha256"], f"{product} archive SHA-256 differs")
        lock = read(root / f"{product}-nuplane.lock.json")
        require([canonical_text(p) for p in lock["packages"]] == pair["inventories"][product],
                f"{product} lock does not match the pair inventory")
        if product == "studio":
            pinned_packages = {name.split("/", 1)[1].casefold() for name in pin["files"] if name.startswith("studio/")}
            require(set(package_map(lock)) == pinned_packages, "Studio lock differs from package-manifest package names")
        with tempfile.TemporaryDirectory(prefix=f"elsa-hosted-{product}-") as scratch:
            tmp = Path(scratch)
            layout = oci_layout.unpack(archive, tmp / "joined")
            root_index = read(layout / "index.json")
            require(len(root_index["manifests"]) == 1 and root_index["manifests"][0]["digest"] == expected_index,
                    f"{product} top-level layout does not select the pinned index")
            top = root_index["manifests"][0]
            index = json.loads(oci_layout.read_blob(layout, top))
            children = oci_layout.verify(layout, expected_index)
            require(set(children) == set(prod["children"]), f"{product} children have the wrong platform matrix")
            for platform, child in children.items():
                require(all(child[key] == prod["children"][platform][key] for key in ("manifest", "config")),
                        f"{product} {platform} child or config differs from producer receipt")
                for key, value in core_pair.expected_labels(pin, args.manifest_sha256, product).items():
                    require(child["labels"].get(key) == value, f"{product} {platform} label {key} mismatch")
            result["products"][product] = {"index": expected_index, "archiveSha256": prod["archiveSha256"],
                                          "children": prod["children"], "lockedPackageCount": len(package_map(lock))}
            if not args.load_native:
                continue
            native = children[args.platform]
            descriptor = next(entry for entry in index["manifests"] if entry["digest"] == native["manifest"])
            single = tmp / "single"
            (single / "blobs" / "sha256").mkdir(parents=True)
            (single / "oci-layout").write_bytes((layout / "oci-layout").read_bytes())
            (single / "index.json").write_bytes(oci_layout.canonical({"schemaVersion": 2, "manifests": [descriptor]}))
            for digest in dict.fromkeys([native["manifest"], native["config"], *native["layers"]]):
                os.link(oci_layout.blob_path(layout, digest), oci_layout.blob_path(single, digest))
            source_archive = tmp / "single.tar"
            oci_layout.archive(single, source_archive)
            tag = f"elsa-6620-intake:{tag_suffix}-{product}-{arch}"
            preexisting = subprocess.run(["docker", "image", "inspect", tag], capture_output=True)
            require(preexisting.returncode != 0, f"Fresh intake alias already exists: {tag}")
            owned_aliases.append((tag, (native["manifest"], native["config"])))
            loadable = tmp / "loadable.tar"
            checked = oci_layout.loadable(source_archive, loadable, tag)["image"]
            require((checked["manifest"], checked["config"]) == (native["manifest"], native["config"]),
                    f"{product} native load changed immutable child/config")
            load_received = docker("load", "--input", str(loadable))
            (args.output / f"{product}-docker-load.log").write_text(load_received + "\n")
            image = None
            # The reviewed producer similarly resolves the manifest/config pair
            # because OCI stores can import the child without applying RepoTags.
            for digest in (native["manifest"], native["config"]):
                inspected = subprocess.run(["docker", "image", "inspect", digest], text=True, capture_output=True)
                if inspected.returncode == 0:
                    image = json.loads(inspected.stdout)[0]
                    break
            require(image is not None, f"{product} digest was not visible after Docker load")
            if tag not in (image.get("RepoTags") or []):
                docker("tag", image["Id"], tag)
            require(image["Id"] in (native["manifest"], native["config"]), f"{product} loaded an unexpected image ID")
            require(f"{image['Os']}/{image['Architecture']}" == args.platform, f"{product} loaded wrong architecture")
            require(image["Config"]["Labels"] == native["labels"], f"{product} loaded labels differ")
            config = read(oci_layout.blob_path(layout, native["config"]))
            require(image["RootFS"]["Layers"] == config["rootfs"]["diff_ids"], f"{product} loaded layers differ")
            verified_count = verify_installed(product, image["Id"], image, lock)
            normalized["images"][product] = {"tag": tag, "manifest": native["manifest"], "config": native["config"],
                                             "loadedId": image["Id"], "labels": native["labels"],
                                             "layers": config["rootfs"]["diff_ids"]}
            result["products"][product].update(nativeLoadedId=image["Id"], nativeTag=tag, installedHashesVerified=verified_count)
    if args.load_native:
        (args.output / "inventory.json").write_text(json.dumps(normalized, indent=2) + "\n")
    (args.output / "intake.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(result, indent=2))

def rollback_aliases(aliases):
    for tag, permissible_ids in reversed(aliases):
        seen = subprocess.run(["docker", "image", "inspect", "--format", "{{.Id}}", tag],
                              text=True, capture_output=True)
        if seen.returncode == 0 and seen.stdout.strip() in permissible_ids:
            subprocess.run(["docker", "image", "rm", tag], check=True, stdout=subprocess.DEVNULL)


if __name__ == "__main__":
    owned_aliases = []
    try:
        run(owned_aliases)
    except BaseException as error:
        rollback_aliases(owned_aliases)
        if isinstance(error, (ValueError, KeyError)):
            sys.exit(f"Intake rejected: {error}")
        raise
