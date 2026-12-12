#!/usr/bin/env python3
"""Prove normal browser sign-in with one inventoried Core Server and Studio pair."""

import argparse
import base64
from contextlib import ExitStack
import hashlib
import json
from pathlib import Path
import platform
import secrets
import subprocess
import tempfile


ROOT = Path(__file__).resolve().parents[2]
BROWSER = ROOT / "tools/contributor-pair-proof/core-signin.mjs"
BROWSER_IMAGE = "mcr.microsoft.com/playwright@sha256:5b8f294aff9041b7191c34a4bab3ac270157a28774d4b0660e9743297b697e48"
FEATURES = "CShells__Shells__default__Features__"


def docker(*args):
    return subprocess.check_output(("docker", *args), text=True).strip()


def disposable_signing_key():
    """Use a fresh PKCS#8 RSA key for this isolated first-party token exchange."""
    generated = subprocess.run(("openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048"),
                               capture_output=True, check=True)
    encoded = subprocess.run(("openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER"),
                             input=generated.stdout, capture_output=True, check=True)
    return base64.b64encode(encoded.stdout).decode("ascii")


def image_identity(reference, inventoried, source, package_run, manifest, arch):
    image = json.loads(docker("image", "inspect", "--format", "{{json .}}", reference))
    expected = inventoried
    if image["Id"] not in (expected["manifest"], expected["config"]):
        raise ValueError(f"{reference} is not the inventoried {arch} image")
    if (image["Os"], image["Architecture"]) != ("linux", arch):
        raise ValueError(f"{reference} has the wrong native platform")
    labels = image["Config"].get("Labels") or {}
    for key, value in (("org.opencontainers.image.revision", source),
                       ("io.elsaworkflows.package-run", package_run),
                       ("io.elsaworkflows.package-manifest-sha256", manifest)):
        if labels.get(key) != value:
            raise ValueError(f"{reference} has the wrong {key} label")
    return image["Id"]


def start(stack, name, image, network, settings, directory, mounts=()):
    env_file = directory / f"{name}.env"
    env_file.write_text("".join(f"{key}={value}\n" for key, value in settings.items()))
    env_file.chmod(0o600)
    options = ["create", "--pull", "never", "--network", network, "--network-alias", name,
               "--env-file", str(env_file)]
    for mount in mounts:
        options.extend(("--mount", mount))
    container = docker(*options, image)
    stack.callback(subprocess.run, ("docker", "rm", "-f", "-v", container),
                   stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
    docker("start", container)
    return container



def run_browser(network, server_url, studio_url, password, phase):
    browser = subprocess.run(("docker", "run", "--rm", "-i", "--pull", "never",
                              "--network", network, "--read-only", "--tmpfs", "/tmp",
                              "--shm-size", "512m", "--mount",
                              f"type=bind,src={BROWSER.parent},dst=/harness,readonly",
                              "--entrypoint", "node", BROWSER_IMAGE, "/harness/core-signin.mjs"),
                             input=json.dumps({"serverUrl": server_url, "studioUrl": studio_url,
                                               "serverAddress": "core-server",
                                               "studioAddress": "core-studio",
                                               "password": password}),
                             capture_output=True, text=True, timeout=220)
    if browser.returncode:
        lines = [line for line in browser.stdout.splitlines() if line.strip()]
        try:
            failure = json.loads(lines[-1])
            stage = failure.get("stage") if failure.get("stage") in (
                "server-ready", "studio-ready", "loopback-relays", "launch", "studio-navigation",
                "login-form", "login-submit", "studio-return",
                "workflow-list", "workflow-list-render", "authenticated-session") else "unknown"
            location = failure.get("location") if failure.get("location") in (
                "/workflows/definitions", "/_elsa/identity/login", "other") else "unknown"
            unable = failure.get("unableToSignIn") is True
            bootstrap = [status for status in failure.get("bootstrapStatuses", [])
                         if isinstance(status, int) and 100 <= status <= 599][:5]
            heading = failure.get("headingSeen") is True
            responses = [status for status in failure.get("definitionStatuses", [])[:10]
                         if isinstance(status, int) and 100 <= status <= 599]
            session = failure.get("session") if isinstance(failure.get("session"), dict) else {}
            modules = failure.get("modules") if isinstance(failure.get("modules"), dict) else {}
            state = session.get("state")
            ui = {
                "modulesFailed": failure.get("modulesFailed") is True,
                "tokenRequestFailed500": failure.get("tokenRequestFailed500") is True,
                "sessionCode": session.get("code") if session.get("code") in (0, 200, 401) else 0,
                "sessionState": state if state in ("authenticated", "anonymous", "unknown", "other") else "unknown",
                "modulesCode": modules.get("code") if modules.get("code") in (0, 200) else 0,
                "workflowsModule": modules.get("workflows") is True,
                "pageErrorCount": min(max(failure.get("pageErrorCount", 0), 0), 100)
                                  if isinstance(failure.get("pageErrorCount", 0), int) else 0,
                "capabilityStatuses": [status for status in failure.get("capabilityStatuses", [])[:10]
                                       if isinstance(status, int) and 100 <= status <= 599],
                "failedRequestCount": min(max(failure.get("failedRequestCount", 0), 0), 100)
                                      if isinstance(failure.get("failedRequestCount", 0), int) else 0,
            }
        except (IndexError, json.JSONDecodeError):
            stage = "unknown"
            location, unable, bootstrap, heading, responses, ui = "unknown", False, [], False, [], {}
        patterns = ("ERR_MODULE_NOT_FOUND", "Cannot find package", "ENOENT", "EACCES", "EISDIR",
                    "SyntaxError", "TypeError", "ReferenceError", "browserType.launch", "page.goto",
                    "locator.waitFor", "TimeoutError", "ECONNREFUSED", "Error response from daemon",
                    "Permission denied", "read-only file system")
        category = next((name for name in patterns if name in browser.stderr), "other")
        diagnostic = hashlib.sha256(browser.stderr.encode()).hexdigest()[:12]
        raise RuntimeError(f"Core pair browser sign-in failed in {phase} at {stage} "
                           f"(exit {browser.returncode}, {category}, location {location}, "
                           f"unable-to-sign-in {unable}, heading {heading}, bootstrap {bootstrap}, "
                           f"definition-responses {responses}, ui {ui}, "
                           f"{len(lines)} output lines, diagnostic {diagnostic})")
    result = json.loads(browser.stdout)
    if result.get("result") != "authenticated-workflow-definitions":
        raise RuntimeError("Core pair browser did not reach the authenticated workflow list")
    return result



def prove(inventory, server, studio):
    record = json.loads(inventory.read_text())
    platform_id = record["platform"]
    if platform_id not in ("linux/amd64", "linux/arm64"):
        raise ValueError("Core pair inventory has an unsupported platform")
    arch = platform_id.split("/")[1]
    if platform.machine().lower() not in ({"amd64", "x86_64"} if arch == "amd64" else {"arm64", "aarch64"}):
        raise ValueError("Core pair browser check needs the native runner")
    source, run, manifest = (record[key] for key in
                             ("source_sha", "package_run_id", "package_manifest_sha256"))
    identities = {"server": image_identity(server, record["images"]["server"], source, run, manifest, arch),
                  "studio": image_identity(studio, record["images"]["studio"], source, run, manifest, arch)}
    browser_image = json.loads(docker("image", "inspect", "--format", "{{json .}}", BROWSER_IMAGE))
    if (browser_image["Os"], browser_image["Architecture"]) != ("linux", arch):
        raise ValueError("Pinned Playwright image does not match the native platform")
    password = "Core1!" + secrets.token_hex(16)
    signing_key = disposable_signing_key()
    encryption_key = secrets.token_hex(32)
    server_url, studio_url = "http://127.0.0.1:13000", "http://127.0.0.1:14000"
    with tempfile.TemporaryDirectory(prefix="core-pair-signin-") as temp, ExitStack() as stack:
        directory = Path(temp)
        network = docker("network", "create", "--internal", f"core-pair-signin-{secrets.token_hex(6)}")
        stack.callback(subprocess.run, ("docker", "network", "rm", network),
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
        volume = docker("volume", "create", f"core-pair-signin-data-{secrets.token_hex(6)}")
        stack.callback(subprocess.run, ("docker", "volume", "rm", volume),
                       stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
        server_container = start(stack, "core-server", server, network, {
            "ASPNETCORE_ENVIRONMENT": "Production",
            "Cors__AllowedOrigins__0": studio_url,
            f"{FEATURES}FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__0": studio_url,
            f"{FEATURES}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": password,
            f"{FEATURES}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__IsDevelopmentOrDemo": "false",
            f"{FEATURES}FoundationIdentityOpenIddict__SigningKey": signing_key,
            f"{FEATURES}FoundationIdentityOpenIddict__EncryptionKey": encryption_key,
            f"{FEATURES}WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey": secrets.token_hex(32),
        }, directory, mounts=(f"type=volume,source={volume},target=/app/data",))
        start(stack, "core-studio", studio, network, {
            "ASPNETCORE_ENVIRONMENT": "Production",
            "Studio__BackendBaseUrl": server_url,
            "Studio__BackendServerBaseUrl": "http://core-server:8080",
        }, directory)
        initial = run_browser(network, server_url, studio_url, password, "initial")
        docker("restart", server_container)
        after_restart = run_browser(network, server_url, studio_url, password, "after-restart")
    return {"schemaVersion": 1, "profile": "core", "platform": platform_id,
            "source_sha": source, "package_run_id": run, "package_manifest_sha256": manifest,
            "serverImageId": identities["server"], "studioImageId": identities["studio"],
            "network": "internal", "studioAuthentication": "enabled",
            "fixture": {"environment": "Production", "serverUrl": server_url, "studioUrl": studio_url,
                        "serverCorsAllowedOrigin": studio_url, "serverAllowedReturnUrlOrigin": studio_url,
                        "studioBackendBaseUrl": server_url,
                        "studioBackendServerBaseUrl": "http://core-server:8080",
                        "settings": {"ASPNETCORE_ENVIRONMENT": "Production",
                                     "Cors__AllowedOrigins__0": studio_url,
                                     f"{FEATURES}FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__0": studio_url,
                                     "Studio__BackendBaseUrl": server_url,
                                     "Studio__BackendServerBaseUrl": "http://core-server:8080"},
                        "seededAdminPassword": "random-disposable", "seedIsDevelopmentOrDemo": False,
                        "issuer": "https://elsa-identity.local/", "issuerIsDevelopmentOrDemo": False,
                        "signingKey": "random-disposable-pkcs8-rsa2048",
                        "encryptionKey": "separate-random-disposable",
                        "studioAuthBypass": False},
            "browser": initial, "afterRestartBrowser": after_restart,
            "serverRestarted": True, "tokenStore": "disposable-volume"}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--inventory", type=Path, required=True)
    parser.add_argument("--server-image", required=True)
    parser.add_argument("--studio-image", required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.output.exists():
        parser.error(f"Output already exists: {args.output}")
    try:
        result = prove(args.inventory, args.server_image, args.studio_image)
        args.output.write_text(json.dumps(result, indent=2, sort_keys=True) + "\n")
    except (OSError, RuntimeError, ValueError, KeyError, subprocess.SubprocessError) as error:
        parser.exit(1, f"Core pair sign-in failed: {error}\n")


if __name__ == "__main__":
    main()
