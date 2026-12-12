#!/usr/bin/env python3
"""Check native Core builds and join them into the matched Core Server and Studio pair.

  core_pair.py inventory --plan PLAN --package-run RUN --platform linux/ARCH --output DIR
      After `docker buildx bake` in PLAN: describe both single-platform OCI archives,
      check their platform and labels against the package run, check that each starts
      with the layers of its Foundation in RUN/foundations, and collect the resolved
      package inventories.
  core_pair.py pair --package-run RUN --output DIR AMD64_DIR ARM64_DIR
      Join each product's two children into one OCI index, require identical
      resolved inventories on both platforms and equal to the package job's online
      resolution, and write core-pair.json. Each build directory also holds
      smoke/server.json and smoke/studio.json, the Core smoke results for its
      images; they are checked against the inventory and copied to
      DIR/provenance/ARCH/.
"""

import argparse
import base64
import hashlib
import json
from pathlib import Path
import shutil
import tempfile

import oci_layout
import plan_core_pair


PRODUCTS = {"server": "server_foundation", "studio": "studio_foundation"}
SERVER_LOCKS = ("packages.lock.json", "nuplane.lock.json")
SMOKE = "smoke"


def read_json(path):
    return json.loads(path.read_bytes())


def package_run(directory, manifest_sha256=None):
    """The package-run manifest and its SHA-256, checked against MANIFEST_SHA256 unless that is None."""
    manifest = directory / "manifest.json"
    digest = plan_core_pair.file_digest(manifest)
    if manifest_sha256 is not None and (not plan_core_pair.SHA256.fullmatch(manifest_sha256)
                                        or digest != manifest_sha256):
        raise ValueError("Package-run manifest does not match the pinned SHA-256")
    return read_json(manifest), digest


def expected_labels(pin, manifest_sha256, product):
    return {
        "org.opencontainers.image.revision": pin["source_sha"],
        "io.elsaworkflows.package-run": pin["package_run_id"],
        "io.elsaworkflows.package-manifest-sha256": manifest_sha256,
        "org.opencontainers.image.base.name": pin[PRODUCTS[product]],
    }


def foundation_children(run, pin):
    """Each product's pinned Foundation children, read and hashed from RUN/foundations."""
    return {product: oci_layout.verify(run / "foundations" / product, pin[key].rsplit("@", 1)[1])
            for product, key in PRODUCTS.items()}


def check_studio_lock(run, pin, lock):
    """Require the Studio lock to name exactly the Studio packages the package-run manifest pins."""
    pinned = {name[len("studio/"):].casefold(): name for name in pin["files"] if name.startswith("studio/")}
    named = set()
    for entry in lock["packages"]:
        name = pinned.get(f"{entry['id']}.{entry['version']}.nupkg".casefold())
        if entry["version"] != pin["studio_version"] or name is None or name in named:
            raise ValueError(f"The Studio lock names {entry['id']} {entry['version']}, "
                             "which the package run does not pin once")
        if not plan_core_pair.PACKAGE.fullmatch(name):
            raise ValueError(f"Invalid package-run file pin: {name}")
        archive = run / name
        if plan_core_pair.file_digest(archive) != pin["files"][name]:
            raise ValueError(f"{name} differs from the package-run manifest")
        digest = base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode("ascii")
        if entry.get("hash") != f"sha512:{digest}":
            raise ValueError(f"The Studio lock's hash for {entry['id']} is not the pinned package's SHA-512")
        named.add(name)
    if named != set(pinned.values()):
        raise ValueError(f"The Studio lock omits pinned Studio packages: {sorted(set(pinned.values()) - named)}")


def check_image(record, product, platform, pin, manifest_sha256, foundations):
    """Check one native image against the package run. Labels come from build arguments; layers show the base."""
    if record["platform"] != platform:
        raise ValueError(f"{product} image is {record['platform']}, expected {platform}")
    for label, value in expected_labels(pin, manifest_sha256, product).items():
        if record["labels"].get(label) != value:
            raise ValueError(f"{product} image label {label} is {record['labels'].get(label)!r}, expected {value!r}")
    base = foundations[product][platform]["layers"]
    if record["layers"][:len(base)] != base:
        raise ValueError(f"{product} image does not start with the layers of its pinned Foundation")


def inventory(plan, run, platform, output):
    """Evidence for one native build. RUN/foundations holds the package run's Foundation layouts."""
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    pin, manifest_sha256 = package_run(run)
    provenance = read_json(plan / "provenance.json")
    if (provenance["platform"], provenance["package_manifest_sha256"]) != (platform, manifest_sha256):
        raise ValueError("The build plan belongs to another platform or package run")
    foundations = foundation_children(run, pin)
    images = {}
    for product in PRODUCTS:
        record = oci_layout.describe(plan / f"{product}.oci.tar")
        check_image(record, product, platform, pin, manifest_sha256, foundations)
        if provenance.get("foundation_children", {}).get(product) != foundations[product][platform]["manifest"]:
            raise ValueError(f"The {product} plan did not read its Foundation from the package run")
        images[product] = record
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".core-build-", dir=output.parent) as temporary:
        stage = Path(temporary) / "build"
        record_build(plan, pin, manifest_sha256, platform, images, stage)
        stage.rename(output)
    return images


def record_build(plan, pin, manifest_sha256, platform, images, output):
    output.mkdir()
    for product, record in images.items():
        shutil.copyfile(plan / f"{product}.oci.tar", output / f"{product}.oci.tar")
        if oci_layout.sha256_file(output / f"{product}.oci.tar") != record["archiveSha256"]:
            raise ValueError(f"{product}.oci.tar changed while it was inventoried")
    (output / "server-locks").mkdir()
    for lock in SERVER_LOCKS:
        shutil.copyfile(plan / "server-locks" / lock, output / "server-locks" / lock)
    shutil.copyfile(plan / "studio/profile/nuplane.lock.json", output / "studio-nuplane.lock.json")
    shutil.copyfile(plan / "provenance.json", output / "provenance.json")
    if (plan / "bake-metadata.json").is_file():
        shutil.copyfile(plan / "bake-metadata.json", output / "bake-metadata.json")
    plan_core_pair.write_json(output / "inventory.json", {
        "platform": platform,
        "source_sha": pin["source_sha"],
        "package_run_id": pin["package_run_id"],
        "package_manifest_sha256": manifest_sha256,
        "images": images,
    })


def signs_in(result):
    """Whether a Core Server smoke result shows the identity bootstrap discovering the local sign-in provider (#6619)."""
    identity = result.get("identity")
    return (isinstance(identity, dict) and identity.get("bootstrapPath") == "/_elsa/identity/bootstrap"
            and bool(identity.get("provider")) and identity.get("signedInSession") == "authenticated")


def check_smokes(build, entry):
    """Require the Core smoke results in BUILD to name the inventoried images on their platform."""
    results = {}
    for product in PRODUCTS:
        result = read_json(build / SMOKE / f"{product}.json")
        image = entry["images"][product]
        # Docker exposes either the config or the manifest digest as the ID of a loaded image.
        if result.get("imageId") not in (image["manifest"], image["config"]):
            raise ValueError(f"The {entry['platform']} {product} smoke tested {result.get('imageId')}, "
                             "not the inventoried image")
        if result.get("network") != "none":
            raise ValueError(f"The {entry['platform']} {product} smoke did not run with networking disabled")
        checked = "core" in result if product == "server" else (
            (result.get("profile"), result.get("platform")) == ("core", entry["platform"]) and "core" in result["demo"])
        if not checked:
            raise ValueError(f"The {entry['platform']} {product} smoke did not check the Core profile")
        if product == "server" and not signs_in(result):
            raise ValueError(f"The {entry['platform']} server smoke did not check the sign-in the matching Studio needs")
        results[product] = result
    return results


def check_paired_signin(build, entry):
    """Require normal browser sign-in with both children from this native inventory."""
    result = read_json(build / SMOKE / "paired-signin.json")
    expected = {"profile": "core", "platform": entry["platform"],
                "source_sha": entry["source_sha"], "package_run_id": entry["package_run_id"],
                "package_manifest_sha256": entry["package_manifest_sha256"],
                "network": "internal", "studioAuthentication": "enabled"}
    for key, value in expected.items():
        if result.get(key) != value:
            raise ValueError(f"The {entry['platform']} paired sign-in receipt has wrong {key}")
    for product in PRODUCTS:
        image = entry["images"][product]
        observed = result.get(f"{product}ImageId")
        if observed not in (image["manifest"], image["config"]):
            raise ValueError(f"The {entry['platform']} paired sign-in tested the wrong {product} image")
    for phase in ("browser", "afterRestartBrowser"):
        browser = result.get(phase) or {}
        if (browser.get("result") != "authenticated-workflow-definitions"
                or browser.get("bootstrapStatus") != 200
                or browser.get("tokenStatus") != 200
                or browser.get("sessionStatus") != "authenticated"
                or browser.get("definitionsListStatus") != 200
                or browser.get("definitionsListPath") not in (
                    "/design/workflows/definitions", "/design/workflows/definitions/page")
                or not isinstance(browser.get("definitionsListItemCount"), int)
                or browser.get("loadedListState") not in ("empty", "rows")
                or (browser.get("loadedListState") == "empty") != (browser.get("definitionsListItemCount") == 0)
                or browser.get("loginFormSeen") is not True
                or browser.get("studioOriginAfterLogin") is not True
                or browser.get("secureContext") is not True):
            raise ValueError(f"The {entry['platform']} paired browser sign-in did not pass in {phase}")
    if result.get("serverRestarted") is not True or result.get("tokenStore") != "disposable-volume":
        raise ValueError(f"The {entry['platform']} paired browser did not prove a Server restart on the same store")
    fixture = result.get("fixture") or {}
    if (fixture.get("environment") != "Production"
            or fixture.get("seedIsDevelopmentOrDemo") is not False
            or fixture.get("issuerIsDevelopmentOrDemo") is not False
            or fixture.get("issuer") != "https://elsa-identity.local/"
            or fixture.get("serverCorsAllowedOrigin") != fixture.get("studioUrl")
            or fixture.get("serverAllowedReturnUrlOrigin") != fixture.get("studioUrl")
            or fixture.get("studioBackendBaseUrl") != fixture.get("serverUrl")
            or fixture.get("signingKey") != "random-disposable-pkcs8-rsa2048"
            or fixture.get("encryptionKey") != "separate-random-disposable"
            or fixture.get("studioAuthBypass") is not False):
        raise ValueError(f"The {entry['platform']} paired sign-in fixture changed the auth contract")
    return result


def same_bytes(paths, description):
    contents = {path.read_bytes() for path in paths}
    if len(contents) != 1:
        raise ValueError(f"{description} differs between {', '.join(str(path) for path in paths)}")


def pair(run, builds, output, manifest_sha256):
    """Join the native children and record the pair. OUTPUT appears only when every check passed."""
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=".core-pair-", dir=output.parent) as temporary:
        stage = Path(temporary) / "pair"
        receipt = join(run, builds, stage, manifest_sha256)
        stage.rename(output)
    return receipt


def join(run, builds, output, manifest_sha256):
    if output.exists():
        raise ValueError(f"Output directory already exists: {output}")
    pin, manifest_sha256 = package_run(run, manifest_sha256 or "")
    inventories = [read_json(build / "inventory.json") for build in builds]
    platforms = sorted(entry["platform"] for entry in inventories)
    if platforms != sorted(oci_layout.PLATFORMS):
        raise ValueError(f"Expected one build per platform {list(oci_layout.PLATFORMS)}, found {platforms}")
    for entry in inventories:
        if (entry["source_sha"], entry["package_run_id"], entry["package_manifest_sha256"]) != (
                pin["source_sha"], pin["package_run_id"], manifest_sha256):
            raise ValueError(f"The {entry['platform']} build belongs to another package run")
    for lock in SERVER_LOCKS:
        if plan_core_pair.file_digest(run / "online-locks" / lock) != pin["online_locks"][lock]:
            raise ValueError(f"The online {lock} differs from the one the package-run manifest pins")
        same_bytes([build / "server-locks" / lock for build in builds] + [run / "online-locks" / lock],
                   f"Server {lock}")
    same_bytes([build / "studio-nuplane.lock.json" for build in builds], "Studio nuplane.lock.json")
    # The lock travels in the build artifacts; the receipt's Studio inventory comes from it.
    check_studio_lock(run, pin, read_json(builds[0] / "studio-nuplane.lock.json"))
    for build, entry in zip(builds, inventories):
        check_smokes(build, entry)
        check_paired_signin(build, entry)
    foundations = foundation_children(run, pin)
    output.mkdir(parents=True)
    for build, entry in zip(builds, inventories):
        target = output / "provenance" / entry["platform"].split("/")[1]
        target.mkdir(parents=True)
        for product in PRODUCTS:
            shutil.copyfile(build / SMOKE / f"{product}.json", target / f"{product}-smoke.json")
        shutil.copyfile(build / SMOKE / "paired-signin.json", target / "paired-signin.json")
    products = {}
    for product in PRODUCTS:
        layout = output / f"core-{product}"
        joined = oci_layout.merge([build / f"{product}.oci.tar" for build in builds], layout,
                                  ref_name=f"core-{product}-{pin['studio_version']}")
        for entry in inventories:
            child = joined["children"][entry["platform"]]
            # The smoke results name the image by either digest, so both must be the archive's own.
            inventoried = entry["images"][product]
            if (child["manifest"], child["config"]) != (inventoried["manifest"], inventoried["config"]):
                raise ValueError(f"The joined {product} child for {entry['platform']} is not the inventoried image")
            # inventory.json travels with the archive, so check the joined child itself again.
            check_image(child, product, entry["platform"], pin, manifest_sha256, foundations)
        archive_sha256 = oci_layout.archive(layout, output / f"core-{product}.oci.tar")
        shutil.rmtree(layout)
        products[product] = {
            "index": joined["index"],
            "archive": f"core-{product}.oci.tar",
            "archiveSha256": archive_sha256,
            "foundation": pin[PRODUCTS[product]],
            "children": {platform: {"manifest": child["manifest"], "config": child["config"]}
                         for platform, child in sorted(joined["children"].items())},
        }
    for lock in SERVER_LOCKS:
        shutil.copyfile(builds[0] / "server-locks" / lock, output / f"server-{lock}")
    shutil.copyfile(builds[0] / "studio-nuplane.lock.json", output / "studio-nuplane.lock.json")
    server_lock = read_json(output / "server-nuplane.lock.json")
    studio_lock = read_json(output / "studio-nuplane.lock.json")
    receipt = {
        "schemaVersion": 1,
        "profile": "core",
        "source_sha": pin["source_sha"],
        "package_run_id": pin["package_run_id"],
        "package_manifest_sha256": manifest_sha256,
        "studio_version": pin["studio_version"],
        "server_versions_run_id": pin.get("server_versions_run_id"),
        "server_builder_sdk": pin["server_builder_sdk"],
        "foundation_runtime_base": pin["foundation_runtime_base"],
        "products": products,
        "inventories": {
            "server": [f"{entry['id']} {entry['version']}" for entry in server_lock["packages"]],
            "studio": [f"{entry['id']} {entry['version']}" for entry in studio_lock["packages"]],
        },
    }
    plan_core_pair.write_json(output / "core-pair.json", receipt)
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    command = commands.add_parser("inventory")
    command.add_argument("--plan", type=Path, required=True)
    command.add_argument("--package-run", type=Path, required=True)
    command.add_argument("--platform", choices=oci_layout.PLATFORMS, required=True)
    command.add_argument("--output", type=Path, required=True)
    command = commands.add_parser("pair")
    command.add_argument("--package-run", type=Path, required=True)
    command.add_argument("--manifest-sha256", required=True)
    command.add_argument("--output", type=Path, required=True)
    command.add_argument("builds", type=Path, nargs=2)
    args = parser.parse_args()
    try:
        if args.command == "inventory":
            result = inventory(args.plan, args.package_run, args.platform, args.output)
        else:
            result = pair(args.package_run, args.builds, args.output, args.manifest_sha256)
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.exit(1, f"Core pair {args.command} failed: {error}\n")
    print(json.dumps(result, indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
