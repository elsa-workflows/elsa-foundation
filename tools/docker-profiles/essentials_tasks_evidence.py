#!/usr/bin/env python3
"""Exercise Tasks and Forms in Studio on the pinned native Linux AMD64 Essentials pair."""

import argparse
from contextlib import ExitStack
from importlib import import_module
import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
from uuid import uuid4

from smoke import SHELL_FEATURES, docker, read_image_file, wait_ready


# Reuse the image pair, runner checks and Studio topology from the trigger witness.
native = import_module("essentials-amd64-evidence")
BROWSER_PROOF = native.BROWSER_PROOF.with_name("essentials-composed-tasks.mjs")
SERVER_ALIAS = "essentials-server"


def qualify_tasks(output, receipt):
    images = receipt["images"]
    for role, pin in native.IMAGE_PINS.items():
        images[role] = native.pull_verified_image(role, *pin)
    studio_image = images["studio"]["reference"]
    lock = json.loads(read_image_file(studio_image, f"{native.STUDIO_PROFILE}/nuplane.lock.json"))
    modules = sorted([entry["id"] for entry in lock["packages"]] + ["Elsa.Studio.Backends", "Elsa.Studio.FeatureManagement"])
    password = f"Essentials1!{secrets.token_hex(16)}"
    with tempfile.TemporaryDirectory() as temporary, ExitStack() as stack:
        directory = Path(temporary)
        network = f"essentials-tasks-{uuid4().hex[:12]}"
        docker("network", "create", "--internal", "--subnet", "172.30.58.0/24", network)
        stack.callback(native.cleanup, "network", "rm", network)
        native.require(docker("network", "inspect", "--format", "{{.Internal}}", network) == "true",
                       "The Tasks and Forms network must be internal")
        server, started = native.start_container(stack, network, native.SERVER_ADDRESS, SERVER_ALIAS,
                                                 images["server"]["reference"], {
            "ASPNETCORE_ENVIRONMENT": "Development",
            f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": password,
            "Cors__AllowedOrigins__0": native.STUDIO_URL,
            f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__4": native.STUDIO_URL,
        }, directory)
        wait_ready(server, started, 150)
        _, started = native.start_container(stack, network, native.STUDIO_ADDRESS, "essentials-studio", studio_image, {
            "ASPNETCORE_ENVIRONMENT": "Development",
            "Studio__BackendBaseUrl": native.SERVER_URL,
            "Studio__BackendServerBaseUrl": f"http://{SERVER_ALIAS}:8080",
        }, directory)
        native.studio_modules(modules, started)
        subprocess.run(["node", str(BROWSER_PROOF), native.SERVER_URL, native.STUDIO_URL,
                        native.SERVER_ADDRESS, native.STUDIO_ADDRESS, str(output)],
                       input=json.dumps({"password": password}), text=True, check=True, timeout=360)
        native.require((output / "tasks-forms.json").is_file(), "The browser did not record its qualification receipt")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    output = parser.parse_args().output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    report = {
        "conclusion": "failure",
        "qualificationSource": os.environ.get("GITHUB_SHA"),
        "workflowSource": os.environ.get("GITHUB_WORKFLOW_SHA"),
        "runId": os.environ.get("GITHUB_RUN_ID"),
        "runAttempt": os.environ.get("GITHUB_RUN_ATTEMPT"),
        "imageSource": native.IMAGE_SOURCE,
        "images": {},
    }
    try:
        report["runner"] = native.verify_native_runner()
        qualify_tasks(output, report)
        report["conclusion"] = "success"
    finally:
        (output / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
