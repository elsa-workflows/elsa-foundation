#!/usr/bin/env python3
"""Build a stock Core pair from Elsa's offline composition plan using the released Rivetline tool."""

import argparse
import json
from pathlib import Path
import shutil
import subprocess

import core_pair
import plan_core_pair

TOOLS = Path(__file__).resolve().parent / "rivetline"
EVIDENCE = ("distribution.recipe.json", "distribution.lock.json", "build-receipt.json")
PRODUCTS = core_pair.PRODUCTS
read = core_pair.read_json
write = plan_core_pair.write_json


def prepare(plan):
    """Export the locked assembler payload without baking either final image."""
    bake = read(plan / "bake.json")
    server = bake["target"]["server"]
    # Reuse the exact resolver and prepare stages from the selected release source.
    dockerfile = (plan / "server/Dockerfile").read_text()
    prefix, separator, _ = dockerfile.partition("\nFROM ${FOUNDATION_IMAGE}\n")
    if not separator or " AS prepare\n" not in prefix:
        raise ValueError("Missing stock Server assembly stage")
    (plan / "server/Payload.Dockerfile").write_text(
        prefix + "\nFROM scratch AS payload\nCOPY --from=prepare /out/ /\n")
    bake["target"]["payload"] = {**server, "dockerfile": "Payload.Dockerfile",
                                  "target": "payload", "output": ["type=local,dest=payload"]}
    bake["group"]["default"]["targets"] = ["server-locks", "payload"]
    del bake["target"]["server"], bake["target"]["studio"]
    write(plan / "payload.json", bake)


def final_stage(dockerfile, product):
    """Reuse the pinned final stage. Substitute the verified package context for the original feed."""
    header = ('FROM ${FOUNDATION_IMAGE}\nARG FOUNDATION_IMAGE\n'
              'LABEL org.opencontainers.image.base.name="${FOUNDATION_IMAGE}"\n')
    if dockerfile.count(header) != 1:
        raise ValueError(f"Unexpected {product} Foundation stage")
    stage = dockerfile.split(header)[1]
    replacements = {
        "from=prepare,source=/out/foundation-base.sha256,": "source=foundation-base.sha256,",
        "COPY --from=prepare /out/app/ /app/": "COPY app/ /app/\nCOPY --from=rivetline-packages /*.nupkg /app/profile-packages/",
    } if product == "server" else {
        "COPY profile/ /studio-profile/": "COPY profile/ /studio-profile/\nCOPY --from=rivetline-packages /*.nupkg /studio-profile/packages/",
    }
    for old, new in replacements.items():
        if stage.count(old) != 1:
            raise ValueError(f"Unexpected {product} package staging")
        stage = stage.replace(old, new)
    return stage


def project(plan, run, platform, pin, digest):
    """Use the host's runtime metadata verbatim. Rivetline verifies and stages all package bytes."""
    for name in core_pair.SERVER_LOCKS:
        if plan_core_pair.file_digest(run / "online-locks" / name) != pin["online_locks"][name]:
            raise ValueError(f"Unpinned online lock {name}")
        core_pair.same_bytes([plan / "payload" / name, plan / "server-locks" / name,
                              run / "online-locks" / name], name)
    core_pair.same_bytes([plan / "payload/app/nuplane.lock.json", plan / "server-locks/nuplane.lock.json"],
                         "Server runtime lock")
    core_pair.check_studio_lock(run, pin, read(plan / "studio/profile/nuplane.lock.json"))
    root = plan / "rivetline"
    root.mkdir()
    targets = []
    for product, key in PRODUCTS.items():
        labels = core_pair.expected_labels(pin, digest, product)
        # Rivetline itself emits org.opencontainers.image.base.name.
        text = "FROM rivetline-base\n" + "".join(
            f"LABEL {name}={json.dumps(value)}\n" for name, value in labels.items()
            if name != "org.opencontainers.image.base.name")
        context = root / product
        context.mkdir()
        original = plan / product
        if product == "server":
            feed = "payload/app/profile-packages"
            inventory = "app/nuplane.lock.json"
            shutil.copytree(plan / "payload/app", context / "app", ignore=shutil.ignore_patterns("profile-packages"))
            shutil.copyfile(plan / "payload/foundation-base.sha256", context / "foundation-base.sha256")
            shutil.copyfile(original / "shells.json", context / "shells.json")
        else:
            feed = "studio/profile/packages"
            inventory = "profile/nuplane.lock.json"
            shutil.copytree(original / "profile", context / "profile", ignore=shutil.ignore_patterns("packages"))
            for file in original.glob("*.json"):
                shutil.copyfile(file, context / file.name)
        text += final_stage((original / "Dockerfile").read_text(), product)
        (context / "Dockerfile").write_text(text)
        targets.append({"name": product, "platform": platform, "baseImage": pin[key],
                        "baseLayout": f"bases/{product}", "context": product,
                        "packageFeed": f"../{feed}", "packageInventory": f"{product}/{inventory}",
                        "allowPrerelease": True})
        shutil.copytree(run / "foundations" / product, root / "bases" / product)
    recipe = root / EVIDENCE[0]
    write(recipe, {"schemaVersion": 1, "source": {"repository": "https://github.com/elsa-workflows/elsa-foundation",
                                                "revision": pin["source_sha"]}, "targets": targets})
    return recipe


def check_receipt(evidence, images, locks, platform, pin, foundations):
    receipt = read(evidence / "build-receipt.json")
    lock = read(evidence / "distribution.lock.json")
    recipe = read(evidence / "distribution.recipe.json")

    def digest(file):
        return "sha256:" + plan_core_pair.file_digest(evidence / file)

    if (receipt["builderVersion"].split("+")[0] != "1.0.0" or
            receipt["source"] != recipe["source"] or
            receipt["source"]["revision"] != pin["source_sha"] or
            receipt["recipeSha256"] != digest("distribution.recipe.json") or
            lock["recipeSha256"] != receipt["recipeSha256"] or
            receipt["lockSha256"] != digest("distribution.lock.json")):
        raise ValueError("Rivetline builder, source, recipe or lock mismatch")
    if [(t["name"], t["platform"], t["baseImage"]) for t in recipe["targets"]] != [
            (role, platform, pin[key]) for role, key in PRODUCTS.items()]:
        raise ValueError("Unexpected Core recipe targets")
    for doc in (lock, receipt):
        if [t["name"] for t in doc["targets"]] != list(PRODUCTS):
            raise ValueError("Expected the complete stock Core pair")
        for t in doc["targets"]:
            role = t["name"]
            packages = [(p["id"], p["version"], p["sha512"]) for p in t["packages"]]
            expected = [(p["id"], p["version"], p["hash"].removeprefix("sha512:"))
                        for p in locks[role]["packages"]]
            if ((t["platform"], t["baseImage"]) != (platform, pin[PRODUCTS[role]]) or
                    sorted(packages) != sorted(expected)):
                raise ValueError(f"Unexpected {role} package inventory or base")
            if doc is receipt:
                image = images[role]
                if (t["basePlatformDigest"] != foundations[role][platform]["manifest"] or
                        t["imageManifestDigest"] != image["manifest"] or t["configDigest"] != image["config"] or
                        t["archiveSha256"] != "sha256:" + image["archiveSha256"].removeprefix("sha256:")):
                    raise ValueError(f"Unexpected {role} OCI receipt")


def history(*arguments):
    # The producer owns one isolated docker-container builder per runner.
    return subprocess.check_output(["docker", "buildx", "history", *arguments])


def refs():
    return set(history("ls", "--format", "{{.Ref}}").decode().splitlines())


def capture_provenance(evidence, previous, images):
    """Match only the locked invocation's BuildKit records, even on a full cache hit."""
    records = {}
    for ref in refs() - previous:
        record = json.loads(history("inspect", "--format", "json", ref))
        if record["Status"] != "completed":
            continue
        attachments = record["Attachments"]
        for role, image in images.items():
            if not any(a["Digest"] == image["manifest"] for a in attachments):
                continue
            if role in records:
                raise ValueError(f"Ambiguous replay provenance for {role}")
            provenance, = [a for a in attachments if a["Type"] == "https://slsa.dev/provenance/v1"]
            (evidence / f"{role}-provenance.json").write_bytes(
                history("inspect", "attachment", ref, provenance["Digest"]))
            records[role] = {"ref": ref, "manifest": image["manifest"], "provenance": provenance["Digest"]}
    write(evidence / "replay-builds.json", records)


def check_provenance(evidence, images, pin):
    records = read(evidence / "replay-builds.json")
    if set(records) != set(PRODUCTS):
        raise ValueError("Missing native replay provenance")
    for role, record in records.items():
        path = evidence / f"{role}-provenance.json"
        if (record["manifest"] != images[role]["manifest"] or
                record["provenance"] != "sha256:" + plan_core_pair.file_digest(path)):
            raise ValueError(f"Changed {role} replay provenance")
        base = pin[PRODUCTS[role]].split("@sha256:")[1]
        materials = read(path)["buildDefinition"]["resolvedDependencies"]
        if not any(item["digest"].get("sha256") == base for item in materials):
            raise ValueError(f"Unexpected {role} replay Foundation")


def assemble(plan, run, platform, expected):
    pin, digest = core_pair.package_run(run, expected)
    recipe = project(plan, run, platform, pin, digest)
    lock = recipe.parent / "distribution.lock.json"
    if lock.exists() or any((plan / f"{role}.oci.tar").exists() for role in PRODUCTS):
        raise ValueError("Use a fresh plan for Rivetline")
    initial, replay = plan / "resolution", plan / "replay"
    command = ["dotnet", "tool", "run", "rivetline", "--", "build", "--recipe", str(recipe), "--lock", str(lock)]
    subprocess.run(command + ["--output", str(initial)], cwd=TOOLS, check=True)
    previous = refs()
    subprocess.run(command + ["--locked", "--output", str(replay)], cwd=TOOLS, check=True)
    evidence = plan / "rivetline-evidence"
    evidence.mkdir()
    for path in (recipe, lock, replay / "build-receipt.json"):
        shutil.copyfile(path, evidence / path.name)
    for product in PRODUCTS:
        archive = f"{product}.oci.tar"
        (replay / archive).rename(plan / archive)
    images = {role: core_pair.oci_layout.describe(plan / f"{role}.oci.tar") for role in PRODUCTS}
    locks = {"server": read(plan / "server-locks/nuplane.lock.json"), "studio": read(plan / "studio/profile/nuplane.lock.json")}
    check_receipt(evidence, images, locks, platform, pin, core_pair.foundation_children(run, pin))
    capture_provenance(evidence, previous, images)
    check_provenance(evidence, images, pin)


def verify_pair(pair, builds, run, expected):
    """Recheck receipts against the native archives and the actual joined children before retention."""
    pin, _ = core_pair.package_run(run, expected)
    foundations = core_pair.foundation_children(run, pin)
    joined = read(pair / "core-pair.json")
    locks = {role: read(pair / f"{role}-nuplane.lock.json") for role in PRODUCTS}
    for arch in ("amd64", "arm64"):
        build = builds / arch
        platform = f"linux/{arch}"
        images = read(build / "inventory.json")["images"]
        for role, image in images.items():
            child = joined["products"][role]["children"][platform]
            if (core_pair.oci_layout.sha256_file(build / f"{role}.oci.tar") != image["archiveSha256"] or
                    any(child[key] != image[key] for key in ("manifest", "config"))):
                raise ValueError(f"{role} {platform} differs from the native archive")
        resume = read(pair / "provenance" / arch / "server-smoke.json")["sqliteEventResume"]
        if resume["markerCount"] != 1 or resume["resumed"]["status"] not in ("Completed", "Finished"):
            raise ValueError(f"Incomplete SQLite resume on {platform}")
        dest = pair / "provenance" / arch / "rivetline"
        dest.mkdir()
        for name in (*EVIDENCE, "replay-builds.json", "server-provenance.json", "studio-provenance.json"):
            shutil.copyfile(build / "rivetline" / name, dest / name)
        check_receipt(dest, images, locks, platform, pin, foundations)
        check_provenance(dest, images, pin)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("prepare").add_argument("plan", type=Path)
    build = commands.add_parser("build")
    build.add_argument("plan", type=Path)
    build.add_argument("--platform", choices=core_pair.oci_layout.PLATFORMS, required=True)
    verify = commands.add_parser("verify-pair")
    verify.add_argument("pair", type=Path)
    verify.add_argument("--builds", type=Path, required=True)
    for command in (build, verify):
        command.add_argument("--package-run", type=Path, required=True)
        command.add_argument("--manifest-sha256", required=True)
    args = parser.parse_args()
    if args.command == "prepare":
        prepare(args.plan.resolve())
    elif args.command == "build":
        assemble(args.plan.resolve(), args.package_run.resolve(), args.platform, args.manifest_sha256)
    else:
        verify_pair(args.pair, args.builds, args.package_run, args.manifest_sha256)
