#!/usr/bin/env python3
"""Verify one approved producer pair and record its native Core AMD64 startup and catalogs."""

import argparse
import importlib.util
import json
import os
from pathlib import Path, PurePosixPath
import platform
import re
import secrets
import shutil
import subprocess
import sys
import tempfile
import time
from types import SimpleNamespace
import zipfile

from oci_layout import sha256_file
from plan_core_pair import PACKAGE


REPOSITORY = "elsa-workflows/elsa-foundation"
NATIVE_PLATFORM = "linux/amd64"
HARNESS = Path(__file__).with_name("core_amd64_intake.py")
HARNESS_BUNDLE_SHA256 = "d157147c900f3f54f64721cadf551f42ab962da2276a7f80044280b79178db28"
INTAKE_SHA256 = "ef58e58e334418a92c0b9ab14330a39181cec4c8ea8d4306ab43bf8afe7848e4"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def read(path):
    return json.loads(path.read_bytes())


def write(path, value):
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def native_runner():
    require(os.environ.get("RUNNER_ENVIRONMENT") == "github-hosted", "A GitHub-hosted runner is required")
    require((platform.system(), platform.machine()) == ("Linux", "x86_64"), "Native Linux x86_64 is required")
    daemon = subprocess.check_output(
        ["docker", "info", "--format", "{{.OSType}}/{{.Architecture}}"], text=True).strip()
    require(daemon in {"linux/x86_64", NATIVE_PLATFORM}, f"Native AMD64 Docker required, observed {daemon}")
    return daemon


def dispatch_input(name, pattern):
    value = os.environ.get(name, "")
    require(re.fullmatch(pattern, value) is not None, f"Invalid {name}")
    return value


def api(path):
    return json.loads(subprocess.check_output(["gh", "api", f"repos/{REPOSITORY}/{path}"]))


def successful_main_run(run, source, workflow):
    return (run["path"], run["head_branch"], run["head_sha"], run["status"], run["conclusion"]) == (
        f".github/workflows/{workflow}", "main", source, "completed", "success")


def download_archive(run, artifact_id, checksum, name, target):
    metadata = api(f"actions/artifacts/{artifact_id}")
    producer = metadata["workflow_run"]
    require((metadata["id"], metadata["name"], metadata["digest"], metadata["expired"]) ==
            (int(artifact_id), name, f"sha256:{checksum}", False), f"{name} Actions artifact metadata differs")
    require((producer["id"], producer["head_sha"], producer["head_branch"]) ==
            (run["id"], run["head_sha"], "main"), f"{name} belongs to another producer run")
    with target.open("xb") as stream:
        subprocess.run(["gh", "api", f"repos/{REPOSITORY}/actions/artifacts/{artifact_id}/zip"],
                       stdout=stream, check=True)
    require(sha256_file(target) == checksum, f"{name} downloaded ZIP SHA-256 differs")
    return {"id": int(artifact_id), "name": name, "sha256": checksum}


def extract_member(archive, name, destination):
    path = PurePosixPath(name)
    require(not path.is_absolute() and ".." not in path.parts and
            "\\" not in name and path.as_posix() == name,
            f"Unexpected archived path: {name}")
    target = destination.joinpath(*path.parts)
    target.parent.mkdir(parents=True, exist_ok=True)
    with archive.open(name) as contents, target.open("xb") as stream:
        shutil.copyfileobj(contents, stream)
    return target


def unpack_pair(archive, output):
    names = [entry.filename for entry in archive.infolist() if not entry.is_dir()]
    require(len(set(names)) == len(names), "Pair ZIP has duplicate paths")
    checksums = {}
    for line in archive.read("SHA256SUMS").decode("ascii").splitlines():
        match = re.fullmatch(r"([0-9a-f]{64})  \./(.+)", line)
        require(match is not None, "Invalid pair SHA256SUMS row")
        checksum, name = match.groups()
        require(name not in checksums, f"Duplicate pair checksum path: {name}")
        checksums[name] = checksum
    require(set(checksums) == set(names) - {"SHA256SUMS"}, "Pair checksum list differs from ZIP contents")
    for name, checksum in checksums.items():
        target = extract_member(archive, name, output)
        require(sha256_file(target) == checksum, f"Pair member SHA-256 differs: {name}")
    return len(checksums)


def prepare(work, evidence):
    daemon = native_runner()
    source = dispatch_input("CORE_SOURCE", r"[0-9a-f]{40}")
    run_id = dispatch_input("CORE_PRODUCER_RUN", r"[1-9][0-9]{0,18}")
    pair_id = dispatch_input("CORE_PAIR_ARTIFACT", r"[1-9][0-9]{0,18}")
    package_id = dispatch_input("CORE_PACKAGE_RUN_ARTIFACT", r"[1-9][0-9]{0,18}")
    pair_sha = dispatch_input("CORE_PAIR_SHA256", r"[0-9a-f]{64}")
    package_sha = dispatch_input("CORE_PACKAGE_RUN_SHA256", r"[0-9a-f]{64}")
    require(pair_id != package_id, "Expected separate pair and package run archives")
    tip = dispatch_input("GITHUB_SHA", r"[0-9a-f]{40}")
    require(api(f"compare/{source}...{tip}")["status"] in {"ahead", "identical"},
            "The producer source is outside the executing main history")
    run = api(f"actions/runs/{run_id}")
    require((run["id"], run["event"], run["run_attempt"], run["actor"]["login"]) ==
            (int(run_id), "workflow_dispatch", 1, "sfmskywalker") and
            successful_main_run(run, run["head_sha"], "docker.yml"), "Expected the successful first owner producer run")
    ci_runs = api(f"actions/workflows/ci.yml/runs?branch=main&event=push&status=success&head_sha={source}")["workflow_runs"]
    ci = next((item for item in ci_runs if successful_main_run(item, source, "ci.yml")), None)
    require(ci is not None, "No successful push CI for the exact producer source")

    run_key = f"{run_id}.1"
    pair_zip, package_zip = work / "pair.zip", work / "package-run.zip"
    pair_artifact = download_archive(run, pair_id, pair_sha, f"core-pair-{run_key}", pair_zip)
    package_artifact = download_archive(run, package_id, package_sha, f"core-package-run-{run_key}", package_zip)
    pair_root = work / "pair"
    with zipfile.ZipFile(pair_zip) as archive:
        verified_members = unpack_pair(archive, pair_root)
    pair = read(pair_root / "core-pair.json")
    manifest_path = pair_root / "package-run-manifest.json"
    manifest = read(manifest_path)
    require(all((record["source_sha"], record["package_run_id"]) == (source, run_key)
                for record in (pair, manifest)), "The archive receipts differ from the approved source or attempt")
    require(pair["package_manifest_sha256"] == sha256_file(manifest_path), "Pair package manifest pin differs")
    packages_run = api(f"actions/runs/{int(manifest['server_versions_run_id'])}")
    require(successful_main_run(packages_run, source, "packages.yml"),
            "Package versions were not produced by successful Packages on the exact source")

    with zipfile.ZipFile(package_zip) as archive:
        names = archive.namelist()
        require(len(set(names)) == len(names), "Package run ZIP has duplicate paths")
        require(archive.read("manifest.json") == manifest_path.read_bytes(),
                "Package run manifest differs from the pair's copy")
        for name, checksum in manifest["files"].items():
            if name.startswith("studio/"):
                require(PACKAGE.fullmatch(name) is not None, f"Invalid Studio package path: {name}")
                target = extract_member(archive, name, work)
                require(sha256_file(target) == checksum, f"Studio package SHA-256 differs: {name}")
    pair_zip.unlink()
    package_zip.unlink()

    evidence.mkdir()
    write(evidence / "producer.json", {
        "source": source, "executingMain": tip, "nativeDocker": daemon,
        "producerRun": int(run_id), "producerAttempt": 1, "packageRun": run_key,
        "ciRun": ci["id"], "versionsRun": packages_run["id"],
        "pairArtifact": pair_artifact, "packageRunArtifact": package_artifact,
        "pairManifestSha256": sha256_file(pair_root / "core-pair.json"),
        "packageManifestSha256": pair["package_manifest_sha256"],
        "pairMembersVerified": verified_members,
    })


def server_catalog(candidate, image):
    sys.path.insert(0, str(candidate / "tools/docker-profiles"))
    import smoke

    password = f"Core1!{secrets.token_hex(16)}"
    settings = {
        "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": password,
        "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__IsDevelopmentOrDemo": "false",
        "FoundationIdentityOpenIddict__SigningKey": smoke.disposable_signing_key(),
        "FoundationIdentityOpenIddict__EncryptionKey": secrets.token_hex(32),
        "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey": secrets.token_hex(32),
    }
    with tempfile.TemporaryDirectory(prefix="core-amd64-server-") as directory:
        fixture = Path(directory)
        tls = fixture / "tls"
        tls.mkdir()
        cert, key = tls / "cert.pem", tls / "key.pem"
        subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                        "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1",
                        "-out", cert, "-keyout", key], capture_output=True, check=True)
        # The host fixture is private. The unprivileged container reads the key from a read-only mount.
        key.chmod(0o644)
        env = fixture / "server.env"
        with env.open("x", encoding="utf-8") as file:
            env.chmod(0o600)
            file.write(
                "ASPNETCORE_ENVIRONMENT=Production\n"
                "ELSA_PROFILE_SMOKE_HTTPS=1\n"
                "ASPNETCORE_URLS=http://+:8080;https://+:8443\n"
                f"ASPNETCORE_Kestrel__Certificates__Default__Path={smoke.SMOKE_TLS_DIRECTORY}/cert.pem\n"
                f"ASPNETCORE_Kestrel__Certificates__Default__KeyPath={smoke.SMOKE_TLS_DIRECTORY}/key.pem\n"
            )
            for name, value in settings.items():
                file.write(f"{smoke.SHELL_FEATURES}{name}={value}\n")
        container = smoke.docker("create", "--pull", "never", "--network", "none", "--platform",
                                 NATIVE_PLATFORM, "--env-file", str(env), "--mount",
                                 f"type=bind,source={tls},target={smoke.SMOKE_TLS_DIRECTORY},readonly", image)
        try:
            smoke.docker("start", container)
            seconds, _ = smoke.wait_ready(container, time.monotonic(), 120)
            challenge, login = smoke.authenticate(container, SimpleNamespace(username="admin", password=password))
            return {"imageId": image, "readyHttp": 200, "readySeconds": seconds, "transport": "loopback-https",
                    "authenticatedCatalog": smoke.verify_core_profile(container)["core"],
                    "identity": smoke.verify_core_sign_in(container)["identity"],
                    "anonymousCatalogChallenge": challenge, "loginStatus": login}
        finally:
            smoke.docker("rm", "-f", "-v", container)


def studio_catalog(candidate, work, image, version):
    profiles = candidate / "studio/docker/profiles"
    context = work / "studio-context"
    subprocess.run([sys.executable, profiles / "essentials/prepare.py", work / "studio",
                    "--profile-source", profiles / "core", "--version", version, "--output", context], check=True)
    spec = importlib.util.spec_from_file_location("core_studio_smoke", profiles / "essentials/smoke.py")
    studio_smoke = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(studio_smoke)
    expected = studio_smoke.profile_expectations("core", context)
    with studio_smoke.run_isolated(image, NATIVE_PLATFORM, work / "studio-startup.log") as container:
        default = studio_smoke.verify_default_auth(container, expected["modules"], expected["archives"], 120)
    return {"imageId": image, "modules": sorted(default["assets"]), "defaultAuth": default}


def qualify(work, evidence):
    native_runner()
    require(sha256_file(HARNESS) == INTAKE_SHA256, "The reviewed native intake script SHA-256 differs")
    pins = read(evidence / "producer.json")
    candidate = Path(os.environ["GITHUB_WORKSPACE"]) / "qualification-source"
    checkout = subprocess.check_output(["git", "-C", candidate, "rev-parse", "HEAD"], text=True).strip()
    require(checkout == pins["source"], "The qualification checkout differs from the approved producer source")
    pair_root = work / "pair"
    pair = read(pair_root / "core-pair.json")
    intake = evidence / "intake"
    subprocess.run([
        sys.executable, HARNESS, "--tools", candidate / "tools/docker-profiles",
        "--artifact", pair_root, "--source", pins["source"], "--package-run", pins["packageRun"],
        "--manifest-sha256", pins["packageManifestSha256"], "--pair-sha256", pins["pairManifestSha256"],
        "--server-index", pair["products"]["server"]["index"], "--studio-index", pair["products"]["studio"]["index"],
        "--platform", NATIVE_PLATFORM, "--load-native", "--output", intake,
    ], check=True)
    images = read(intake / "inventory.json")["images"]
    write(evidence / "server-startup.json", server_catalog(candidate, images["server"]["loadedId"]))
    write(evidence / "studio-startup.json", studio_catalog(candidate, work, images["studio"]["loadedId"], pair["studio_version"]))
    write(evidence / "qualification.json", {
        "source": pins["source"], "packageRun": pins["packageRun"], "platform": NATIVE_PLATFORM,
        "intakeBundleSha256": HARNESS_BUNDLE_SHA256, "intakeScriptSha256": INTAKE_SHA256,
        "workflowScriptSha256": sha256_file(Path(__file__)),
        "installedPackages": "verified", "serverReadinessAndCatalog": "passed", "studioStartupAndModules": "passed",
        "browserJourney": "not-run", "workflowDurability": "not-run", "extensionWitness": "not-run",
    })


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("phase", choices=("prepare", "qualify"))
    args = parser.parse_args()
    temp = Path(os.environ["RUNNER_TEMP"])
    work = temp / "core-amd64-work"
    evidence = temp / "core-amd64-evidence"
    try:
        if args.phase == "prepare":
            work.mkdir()
            prepare(work, evidence)
        else:
            qualify(work, evidence)
    except (OSError, RuntimeError, KeyError, ValueError, zipfile.BadZipFile) as error:
        parser.exit(1, f"Core AMD64 evidence failed: {error}\n")
    except subprocess.CalledProcessError as error:
        parser.exit(1, f"Core AMD64 {args.phase} command failed with exit {error.returncode}\n")


if __name__ == "__main__":
    main()
