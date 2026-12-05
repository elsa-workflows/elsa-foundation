#!/usr/bin/env python3
"""Run the two remaining #5800 witnesses using fixed native Linux AMD64 images."""

import argparse
from contextlib import ExitStack, contextmanager
from importlib import import_module
import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
import time
from uuid import uuid4

from smoke import (
    COOKIE_DIRECTORY, LOGIN_PATH, SHELL_FEATURES, docker, prepare_cookie_header, read_image_file, read_json, wait_ready,
)


# Reuse the runner, image verification and Studio topology from the completed trigger witness.
native = import_module("essentials-amd64-evidence")
PREDECESSOR_SOURCE = "ef70e5acd7fa8b07cfad4a6c0ca9a229a039f20a"
PREDECESSOR_PIN = (
    "elsaworkflows/elsa-essentials-host",
    "sha256:8dced57b7015fc7db892121297899370134e2d390d47b573cf5b93dc01dd3448",
    "sha256:becc5c79ab88ecd44723610f49e490a9510abac0aa088cd03e8a1d04745b324b",
)
BROWSER_PROOF = native.BROWSER_PROOF.with_name("essentials-composed-tasks.mjs")
UPGRADE_SETTING = f"{SHELL_FEATURES}WorkflowsRuntimeKernelHosting__UpgradeActorStoreFormat"
SERVER_ALIAS = "essentials-server"


def server_settings(password):
    return {
        "ASPNETCORE_ENVIRONMENT": "Development",
        f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": password,
    }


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
            **server_settings(password),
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


def make_data_writable(data):
    # The seed directory and each restored copy live under a private runner directory.
    # Restored SQLite files belong to the runner, while both published images run as UID 1654.
    data.chmod(0o777)
    for path in data.iterdir():
        if not path.is_symlink() and path.is_file() and path.stat().st_uid == os.getuid():
            path.chmod(0o666)


def stop_and_remove(container):
    try:
        if docker("inspect", "--format", "{{.State.Running}}", container) == "true":
            docker("stop", "--time", "30", container)
        code = docker("inspect", "--format", "{{.State.ExitCode}}", container)
        native.require(code == "0", f"Fixture Server did not stop cleanly (exit {code})")
    finally:
        native.cleanup("rm", "-f", "-v", container)


@contextmanager
def start_store_server(reference, network, directory, data, password, *, upgrade=False):
    data.mkdir(exist_ok=True)
    make_data_writable(data)
    settings = {
        **server_settings(password),
        "ConnectionStrings__Elsa": "Data Source=/app/data/elsa-essentials.db",
        f"{SHELL_FEATURES}WorkflowsRuntimeKernelHosting__Provider": "SQLite",
        f"{SHELL_FEATURES}WorkflowsRuntimeKernelHosting__SqlitePath": "/app/data/elsa-kernel.db",
    }
    if upgrade:
        settings[UPGRADE_SETTING] = "true"
    path = directory / "store-server.env"
    path.touch(mode=0o600)
    path.write_text("".join(f"{key}={value}\n" for key, value in settings.items()), encoding="utf-8")
    try:
        container = docker("create", "--init", "--pull", "never", "--network", network, "--env-file", str(path),
                           "--mount", f"type=bind,source={data},target=/app/data", reference)
    finally:
        path.unlink()
    try:
        started = time.monotonic()
        docker("start", container)
        wait_ready(container, started, 150)
        docker("exec", container, "mkdir", "-p", "-m", "700", COOKIE_DIRECTORY)
        login = read_json(container, LOGIN_PATH, {"username": "admin", "password": password}, authenticated=False)
        native.require(login["status"] == "authenticated", "The disposable Server login failed")
        prepare_cookie_header(container)
        yield container
    finally:
        stop_and_remove(container)


def qualify_sqlite(receipt):
    from essentials_store_evidence import prove_store_upgrade

    images = receipt["images"]
    images["server"] = native.pull_verified_image("server", *native.IMAGE_PINS["server"])
    images["predecessor"] = native.pull_verified_image("predecessor", *PREDECESSOR_PIN)
    password = f"Essentials1!{secrets.token_hex(16)}"
    with tempfile.TemporaryDirectory() as temporary, ExitStack() as stack:
        directory = Path(temporary)
        network = f"essentials-store-{uuid4().hex[:12]}"
        docker("network", "create", "--internal", network)
        stack.callback(native.cleanup, "network", "rm", network)
        native.require(docker("network", "inspect", "--format", "{{.Internal}}", network) == "true",
                       "The SQLite qualification network must be internal")

        def start_server(role, data, *, upgrade=False):
            return start_store_server(images[role]["reference"], network, directory, data, password, upgrade=upgrade)

        prove_store_upgrade(start_server, receipt["sqlite"], work=directory)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("leg", choices=("tasks-forms", "sqlite"))
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    report = {
        "leg": args.leg,
        "conclusion": "failure",
        "qualificationSource": os.environ.get("GITHUB_SHA"),
        "workflowSource": os.environ.get("GITHUB_WORKFLOW_SHA"),
        "runId": os.environ.get("GITHUB_RUN_ID"),
        "runAttempt": os.environ.get("GITHUB_RUN_ATTEMPT"),
        "imageSource": native.IMAGE_SOURCE,
        "images": {},
        "completedTriggerReceipt": "https://github.com/elsa-workflows/elsa-foundation/actions/runs/47523827265",
    }
    if args.leg == "sqlite":
        report["sqlite"] = {}
        report["predecessorSource"] = PREDECESSOR_SOURCE
        report["predecessorProducer"] = "https://github.com/elsa-workflows/elsa-foundation/actions/runs/46115033552"
    try:
        report["runner"] = native.verify_native_runner()
        if args.leg == "sqlite":
            qualify_sqlite(report)
        else:
            qualify_tasks(output, report)
        report["conclusion"] = "success"
    finally:
        (output / "report.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
