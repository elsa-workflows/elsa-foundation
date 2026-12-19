#!/usr/bin/env python3
"""Run the two remaining #5800 witnesses using fixed native Linux AMD64 images."""

import argparse
from contextlib import ExitStack, contextmanager
from importlib import import_module
import json
import os
from pathlib import Path
import re
import secrets
import sqlite3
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
SQLITE_CANDIDATE_SOURCE = "0b9f17566babe074e2ea7b3619d3cb7911b1f601"
SQLITE_CANDIDATE_PIN = (
    "elsaworkflows/elsa-essentials-host",
    "sha256:087f23eba1c6e334ebe8fa33f6494d3a5a13e13ed658b93d49aac1f5bd534fea",
    "sha256:30fe106a4f308eca7fc6ed5f29796f676c74769a5ba37fbdef2b32953d185460",
)
BROWSER_PROOF = native.BROWSER_PROOF.with_name("essentials-composed-tasks.mjs")
UPGRADE_SETTING = f"{SHELL_FEATURES}WorkflowsRuntimeKernelHosting__UpgradeActorStoreFormat"
SERVER_ALIAS = "essentials-server"
ACTIVATION_FAILURE = re.compile(
    r"Eager activation of shell 'default' "
    r"((failed because the returned shell was not current|failed|was refused) \(attempt "
    r"|(failed with a fatal exception|could not be classified because of a fatal exception|"
    r"could not be recorded because of a fatal exception) on attempt )([0-9]{1,3})(\)|;)"
)
LOG_BOUNDARY = re.compile(r"^\s*(?:trce|dbug|info|warn|fail|crit):")
EXCEPTION_NAMES = re.compile(
    r"(?:^|--->\s)(?:[A-Za-z][\w]*\.)*"
    r"(StoreFormatException|SqliteException|SqliteHostLockException|DbUpdateException|InvalidOperationException|"
    r"NotSupportedException|IOException|UnauthorizedAccessException|TimeoutException):"
)
ACTIVATION_LOG_BYTES = 256 * 1024
ACTIVATION_REASONS = (
    ("Cannot advance the kernel store from", "store-format-mismatch"),
    ("Unsupported kernel store versions", "store-format-mismatch"),
    ("cannot read the proposed kernel store format", "incompatible-live-owner"),
    ("kernel store version marker changed during migration", "store-marker-changed"),
    ("kernel store version marker is missing", "store-marker-missing"),
    ("kernel store version marker table is missing", "store-marker-missing"),
    ("installed SQLite store definitions differ", "sqlite-definitions-mismatch"),
    ("Incompatible kernel store definitions revision", "sqlite-definitions-revision-mismatch"),
    ("SQLite root issuer and partition count differ", "sqlite-issuer-or-partition-mismatch"),
    ("Cannot acquire the SQLite host lock", "sqlite-host-lock-unavailable"),
    ("SQLite Error 5:", "sqlite-busy"),
    ("SQLite Error 6:", "sqlite-locked"),
    ("SQLite Error 8:", "sqlite-read-only"),
    ("SQLite Error 10:", "sqlite-io-error"),
    ("SQLite Error 14:", "sqlite-open-failed"),
    ("no such table:", "sqlite-table-missing"),
    ("no such column:", "sqlite-column-missing"),
)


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


def first_activation_failure(logs):
    # Match the pinned host's console template. Only fixed labels and the attempt number
    # leave this function, even when exception text or an inner exception contains private data.
    lines = logs.splitlines()
    for index, line in enumerate(lines):
        match = ACTIVATION_FAILURE.search(line)
        if match is None:
            continue
        event, fatal, attempt = match.group(2, 3, 4)
        result = {"attempt": int(attempt)}
        if event == "failed because the returned shell was not current":
            return {**result, "category": "activation-failed", "reason": "shell-not-current"}
        category = "activation-refused" if event == "was refused" else "activation-failed"
        result["category"] = "activation-fatal" if fatal else category
        block = [line]
        for continuation in lines[index + 1:index + 49]:
            if LOG_BOUNDARY.match(continuation) or ACTIVATION_FAILURE.search(continuation):
                break
            block.append(continuation)
        result["exceptionTypes"] = list(dict.fromkeys(
            name for record in block for name in EXCEPTION_NAMES.findall(record.strip())
        ))
        result["reason"] = next((reason for record in block for message, reason in ACTIVATION_REASONS
                                 if message in record), "unclassified")
        return result
    return {"category": "not-observed", "reason": "activation-log-entry-missing"}


def capture_activation_failure(container):
    # Skip startup chatter before bounding the first activation entry. A bounded raw
    # prefix can fill up before the first warning, and a tail can pick a later retry.
    command = '''docker logs "$1" 2>&1 | grep -aE -m1 -A48 -- "$2" | head -c "$3"
codes=("${PIPESTATUS[@]}")
if (( codes[2] != 0 || (codes[1] > 1 && codes[1] != 141) || (codes[1] == 1 && codes[0] != 0) )); then exit 2; fi
exit 0
'''
    try:
        result = subprocess.run(["bash", "-c", command, "activation-log", container,
                                 ACTIVATION_FAILURE.pattern, str(ACTIVATION_LOG_BYTES + 1)],
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=10, check=False)
    except (OSError, subprocess.SubprocessError):
        return {"category": "unavailable", "reason": "container-logs-unavailable"}
    truncated = len(result.stdout) > ACTIVATION_LOG_BYTES
    if result.returncode:
        return {"category": "unavailable", "reason": "container-logs-unavailable"}
    observation = first_activation_failure(result.stdout[:ACTIVATION_LOG_BYTES].decode(errors="replace"))
    if truncated:
        observation["logPrefixTruncated"] = True
    return observation


def capture_stopped_markers(data):
    from essentials_store_evidence import read_stopped_store_markers

    try:
        markers = read_stopped_store_markers(data)
    except FileNotFoundError:
        return {"status": "database-missing"}
    except ValueError:
        return {"status": "invalid-marker"}
    except (OSError, sqlite3.Error):
        return {"status": "database-unreadable"}
    return {"status": "read", **markers}


def stop_and_remove(container, on_stopped=None):
    try:
        if docker("inspect", "--format", "{{.State.Running}}", container) == "true":
            docker("stop", "--time", "30", container)
        code = docker("inspect", "--format", "{{.State.ExitCode}}", container)
        if on_stopped is not None:
            try:
                stopped = docker("inspect", "--format", "{{.State.Running}}", container) == "false"
            except (OSError, subprocess.SubprocessError):
                stopped = False
            if stopped:
                on_stopped()
        native.require(code == "0", f"Fixture Server did not stop cleanly (exit {code})")
    finally:
        native.cleanup("rm", "-f", "-v", container)


@contextmanager
def start_store_server(reference, network, directory, data, password, *, upgrade=False, startup_diagnostics=None):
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
    on_stopped = None
    try:
        try:
            started = time.monotonic()
            docker("start", container)
            wait_ready(container, started, 150)
        except (RuntimeError, OSError, subprocess.SubprocessError):
            if startup_diagnostics is not None:
                startup_diagnostics["activation"] = capture_activation_failure(container)
                startup_diagnostics["stoppedStore"] = {"status": "stop-not-confirmed"}

                def on_stopped():
                    startup_diagnostics["stoppedStore"] = capture_stopped_markers(data)

            raise
        docker("exec", container, "mkdir", "-p", "-m", "700", COOKIE_DIRECTORY)
        login = read_json(container, LOGIN_PATH, {"username": "admin", "password": password}, authenticated=False)
        native.require(login["status"] == "authenticated", "The disposable Server login failed")
        prepare_cookie_header(container)
        yield container
    finally:
        try:
            stop_and_remove(container, on_stopped)
        except (RuntimeError, OSError, subprocess.SubprocessError):
            if on_stopped is None:
                raise
            startup_diagnostics["cleanup"] = "failed"


def qualify_sqlite(receipt):
    from essentials_store_evidence import prove_store_upgrade

    images = receipt["images"]
    images["server"] = native.pull_verified_image("server", *SQLITE_CANDIDATE_PIN)
    images["predecessor"] = native.pull_verified_image("predecessor", *PREDECESSOR_PIN)
    password = f"Essentials1!{secrets.token_hex(16)}"
    with tempfile.TemporaryDirectory() as temporary, ExitStack() as stack:
        directory = Path(temporary)
        network = f"essentials-store-{uuid4().hex[:12]}"
        docker("network", "create", "--internal", network)
        stack.callback(native.cleanup, "network", "rm", network)
        native.require(docker("network", "inspect", "--format", "{{.Internal}}", network) == "true",
                       "The SQLite qualification network must be internal")

        def start_server(role, data, *, upgrade=False, startup_diagnostics=None):
            return start_store_server(images[role]["reference"], network, directory, data, password,
                                      upgrade=upgrade, startup_diagnostics=startup_diagnostics)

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
        "imageSource": SQLITE_CANDIDATE_SOURCE if args.leg == "sqlite" else native.IMAGE_SOURCE,
        "images": {},
        "completedTriggerReceipt": "https://github.com/elsa-workflows/elsa-foundation/actions/runs/47523827265",
    }
    if args.leg == "sqlite":
        report["sqlite"] = {}
        report["candidateProducer"] = "https://github.com/elsa-workflows/elsa-foundation/actions/runs/47646175909"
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
