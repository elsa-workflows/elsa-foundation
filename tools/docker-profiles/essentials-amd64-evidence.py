#!/usr/bin/env python3
"""Exercise the fixed #5800 image pair on a disposable native Linux AMD64 runner."""

import argparse
from contextlib import ExitStack
import json
import os
from pathlib import Path
import platform
import secrets
import subprocess
import tempfile
import time
from urllib.error import URLError
from urllib.parse import quote, urlencode
from urllib.request import ProxyHandler, build_opener
from uuid import uuid4

from profile_acceptance import actor_activity_completions, publish_and_execute
from smoke import (
    LOGIN_PATH, COOKIE_DIRECTORY, SHELL_FEATURES, WRITE_LINE, WRITE_LINE_NODE,
    docker, prepare_cookie_header, profile_activity, read_image_file, read_json,
    request, submit_lean_sequence, verify_manifest, verify_pinned_packages, wait_ready,
)


IMAGE_SOURCE = "46a5109b854abee2ffae3a4701edc726bb38035b"
IMAGE_PINS = {
    "server": (
        "elsaworkflows/elsa-essentials-host",
        "sha256:3faa8a314906cd25f30d23b49abcaaf3f031dfcfae04c7df3db2dd128c5b72e1",
        "sha256:5a45b71416e554f3eb7b83e97e8da29c6d671cc896ea189d3ec945c2ac7b2a0b",
    ),
    "studio": (
        "elsaworkflows/elsa-studio",
        "sha256:8ce873e3c0bd2b0116e5fce6dbd2d85dd3dd96d630e64e4fd580a7156b1678a0",
        "sha256:035d8c48a3e6d77498ad9f7ce889550feca92b4f9e582e4e27fac8e326f14bbf",
    ),
}
SERVER_ADDRESS = "172.30.58.2"
STUDIO_ADDRESS = "172.30.58.3"
SERVER_URL = "http://127.0.0.1:13000"
STUDIO_URL = "http://127.0.0.1:14000"
STUDIO_PROFILE = "/studio-profile"
TRIGGERS = "/runtime/standalone-triggers"
PUBLISH_EVENT = "Elsa.Activities.Primitives.Activities.PublishEvent"
BROWSER_PROOF = Path(__file__).resolve().parents[1] / "contributor-pair-proof" / "essentials-evidence.mjs"


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def verify_native_runner():
    host = f"{platform.system()}/{platform.machine()}"
    engine = docker("version", "--format", "{{.Server.Os}}/{{.Server.Arch}}")
    require(host == "Linux/x86_64" and engine == "linux/amd64",
            f"Native Linux AMD64 is required. Host {host}, Docker engine {engine}.")
    return {"host": host, "engine": engine}


def pull_verified_image(role, repository, index_digest, child_digest):
    index_ref = f"{repository}@{index_digest}"
    child_ref = f"{repository}@{child_digest}"
    index = json.loads(docker("buildx", "imagetools", "inspect", "--raw", index_ref))
    amd64_children = [item["digest"] for item in index["manifests"]
                      if item["platform"].get("os") == "linux" and item["platform"].get("architecture") == "amd64"]
    require(amd64_children == [child_digest], f"Unexpected Linux AMD64 selection for {index_ref}")
    child = json.loads(docker("buildx", "imagetools", "inspect", "--raw", child_ref))
    config_digest = child["config"]["digest"]
    docker("pull", "--platform", "linux/amd64", child_ref)
    image, = json.loads(docker("image", "inspect", child_ref))
    require((image["Os"], image["Architecture"]) == ("linux", "amd64"), f"Wrong platform for {child_ref}")
    require(child_ref in image["RepoDigests"] and image["Id"] in {config_digest, child_digest},
            f"The pulled image does not match the reviewed manifest for {child_ref}")
    # The curated server inherits base labels. Its producer receipt binds the pinned child to source.
    revision = image["Config"]["Labels"].get("org.opencontainers.image.revision")
    if role == "studio":
        require(revision == IMAGE_SOURCE, f"The Studio image does not identify the reviewed source for {child_ref}")
    return {"index": index_ref, "reference": child_ref, "configDigest": config_digest,
            "imageId": image["Id"], "revisionLabel": revision}


def verify_empty_cache(reference):
    files = docker("run", "--rm", "--pull", "never", "--network", "none", "--entrypoint", "sh", reference,
                   "-ec", 'if test -d /app/.nuplane; then find /app/.nuplane -type f -print -quit; fi')
    require(not files, f"The published image already contains Nuplane cache files: {reference}")


def cleanup(*args):
    subprocess.run(["docker", *args], stdout=subprocess.DEVNULL, check=True, timeout=30)


def start_container(stack, network, address, name, reference, settings, directory):
    env_file = directory / f"{name}.env"
    env_file.touch(mode=0o600)
    env_file.write_text("".join(f"{key}={value}\n" for key, value in settings.items()), encoding="utf-8")
    container = docker("create", "--pull", "never", "--network", network, "--ip", address, "--network-alias", name,
                       "--env-file", str(env_file), reference)
    stack.callback(cleanup, "rm", "-f", "-v", container)
    require(docker("inspect", "--format", "{{.HostConfig.NetworkMode}}", container) == network,
            f"{name} uses an unexpected Docker network mode")
    started = time.monotonic()
    docker("start", container)
    return container, started


def studio_modules(expected, started):
    opener = build_opener(ProxyHandler({}))
    while time.monotonic() - started < 150:
        try:
            with opener.open(f"http://{STUDIO_ADDRESS}:8080/_elsa/studio/modules", timeout=3) as response:
                loaded = sorted(module["id"] for module in json.load(response)["modules"])
            if loaded == expected:
                return {"readySeconds": round(time.monotonic() - started, 3), "modules": loaded}
        except URLError:
            pass
        time.sleep(0.5)
    raise RuntimeError("Studio did not load the expected baked modules within 150 seconds")


def change_trigger(container, path, command):
    resource = read_json(container, path)
    change = {"expectedRevision": resource["revision"], "command": command}
    preview = read_json(container, f"{path}/changes/preview", change)
    require(preview["canApply"], f"Trigger preview refused {command['kind']}: {preview['findings']}")
    result = read_json(container, f"{path}/changes/apply", {
        **change, "previewId": preview["previewId"], "requestId": uuid4().hex,
    })
    require(result["revision"] > resource["revision"], f"Trigger revision did not advance for {command['kind']}")


def wait_for_delivery(container, trigger_id, definition_id, version, publication):
    query = urlencode({"triggerId": trigger_id, "limit": 10})
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline:
        deliveries = read_json(container, f"/runtime/standalone-trigger-deliveries?{query}")["items"]
        for delivery in deliveries:
            require(delivery["triggerId"] == trigger_id and delivery["acceptedCount"] == 1
                    and delivery["refusedCount"] == 0, f"Unexpected admission for trigger {trigger_id}")
            recipient, = delivery["recipients"]
            require(recipient["target"] == {"definitionId": definition_id, "slotName": "default"},
                    "Delivery targeted a different workflow or slot")
            reference = recipient.get("executionReference")
            if not reference:
                continue
            execution_id = reference["id"]
            instance = read_json(container, f"/runtime/workflows/instances/{quote(execution_id, safe='')}")["instance"]
            require(not instance["incidentCount"] and instance["status"] not in {"Faulted", "Cancelled"},
                    f"Trigger execution {execution_id} failed")
            if instance["status"] not in {"Completed", "Finished"}:
                continue
            source = instance.get("sourceReferenceId")
            require(source in (None, publication["sourceReferenceId"]), "Run used a different publication reference")
            history = actor_activity_completions(lambda path: read_json(container, path), instance,
                                                 execution_id, publication["artifactId"], source, version)
            event, = [item for item in history if item["executableNodeId"] == WRITE_LINE_NODE]
            return {"deliveryId": delivery["id"], "occurrenceId": delivery["sourceOccurrenceId"],
                    "acceptedTriggerRevision": delivery["acceptedTriggerRevision"],
                    "executionId": execution_id, "status": instance["status"], "activityHistoryEventId": event["historyEventId"]}
        time.sleep(0.5)
    raise RuntimeError(f"Trigger {trigger_id} did not yield an observed completed run within 90 seconds")


def prove_trigger(container, kind, configuration, marker):
    activity = profile_activity(container, WRITE_LINE, WRITE_LINE_NODE, {"text": marker})
    definition, version = submit_lean_sequence(container, marker, [activity])
    publication = read_json(container, f"/publishing/workflows/{quote(version, safe='')}/publish", {})
    trigger = read_json(container, TRIGGERS, {"requestId": uuid4().hex, "name": marker, "typeKey": kind,
                                             "schemaVersion": "1", "configuration": configuration,
                                             **({"http": {"mode": "AsyncFanOut", "admissionPolicy": "RequireAll"}} if kind == "http" else {})})
    path = f"{TRIGGERS}/{quote(trigger['id'], safe='')}"
    change_trigger(container, path, {
        "kind": "AddSubscription", "target": {"definitionId": definition, "slotName": "default"},
        "enabled": True, "invocationRequest": "Grant", "mappings": [],
    })
    change_trigger(container, path, {"kind": "EnableTrigger"})
    admission_status_path = None
    producer = None
    if kind == "http":
        status, body, _ = request(container, f"/workflows/http/{marker}", {}, authenticated=False)
        require(status == 202, f"HTTP fixture returned {status} instead of accepted delivery")
        # The HTTP admission returns the physical source ID. The delivery API returns a resource-scoped ID.
        admission_status_path = f"/runtime/standalone-trigger-deliveries/{quote(json.loads(body)['deliveryId'], safe='')}"
    elif kind == "event":
        activity = profile_activity(container, PUBLISH_EVENT, "publish-event", {"EventName": marker})
        _, producer_version = submit_lean_sequence(container, f"{marker}-producer", [activity])
        producer = publish_and_execute(lambda route, data=None: read_json(container, route, data), producer_version)
        require("publish-event" in producer["executedNodes"], "The Event producer did not execute Publish Event")
    receipt = wait_for_delivery(container, trigger["id"], definition, version, publication)
    if admission_status_path is not None:
        require(read_json(container, admission_status_path)["id"] == receipt["deliveryId"],
                "The HTTP admission did not identify the observed delivery")
    change_trigger(container, path, {"kind": "PauseTrigger"})
    require(marker in docker("logs", container).splitlines(), f"Workflow output missing for {marker}")
    return {**receipt, "triggerId": trigger["id"], "definitionId": definition, "definitionVersionId": version,
            "artifactId": publication["artifactId"], "output": marker, "producer": producer}


def qualify(output, receipt):
    receipt["runner"] = verify_native_runner()
    receipt["images"] = {role: pull_verified_image(role, *pin) for role, pin in IMAGE_PINS.items()}
    server = receipt["images"]["server"]["reference"]
    studio = receipt["images"]["studio"]["reference"]
    for reference in (server, studio):
        verify_empty_cache(reference)
    receipt["coldStartup"] = {"initialNuplaneCachesEmpty": True,
                              "serverPins": verify_pinned_packages(server, allow_add_ons=True),
                              "studioPins": verify_manifest(studio, f"{STUDIO_PROFILE}/desired.json", f"{STUDIO_PROFILE}/nuplane.lock.json")}
    lock = json.loads(read_image_file(studio, f"{STUDIO_PROFILE}/nuplane.lock.json"))
    expected_modules = sorted([entry["id"] for entry in lock["packages"]] + ["Elsa.Studio.Backends", "Elsa.Studio.FeatureManagement"])
    require("Elsa.Studio.UserTasks" in expected_modules, "The pinned Studio profile lacks User Tasks")

    fixture = uuid4().hex[:12]
    password = f"Essentials1!{secrets.token_hex(16)}"
    with tempfile.TemporaryDirectory() as temporary, ExitStack() as stack:
        network = f"essentials-proof-{fixture}"
        docker("network", "create", "--internal", "--subnet", "172.30.58.0/24", network)
        stack.callback(cleanup, "network", "rm", network)
        require(docker("network", "inspect", "--format", "{{.Internal}}", network) == "true",
                "The fixture network is not internal")
        directory = Path(temporary)
        server_container, started = start_container(stack, network, SERVER_ADDRESS, "essentials-server", server, {
            "ASPNETCORE_ENVIRONMENT": "Development",
            "Cors__AllowedOrigins__0": STUDIO_URL,
            f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__4": STUDIO_URL,
            f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": password,
        }, directory)
        seconds, ready = wait_ready(server_container, started, 150)
        receipt["coldStartup"].update({"internalDockerNetwork": True, "serverReadySeconds": seconds, "serverReadiness": ready})
        _, started = start_container(stack, network, STUDIO_ADDRESS, "essentials-studio", studio, {
            "ASPNETCORE_ENVIRONMENT": "Development",
            "Studio__BackendBaseUrl": SERVER_URL, "Studio__BackendServerBaseUrl": "http://essentials-server:8080",
        }, directory)
        receipt["coldStartup"]["studio"] = studio_modules(expected_modules, started)
        receipt["coldStartup"]["networkTopology"] = "internal bridge with host-loopback browser relays"
        docker("exec", server_container, "mkdir", "-p", "-m", "700", COOKIE_DIRECTORY)
        login = read_json(server_container, LOGIN_PATH, {"username": "admin", "password": password}, authenticated=False)
        require(login["status"] == "authenticated", "The disposable Server login failed")
        prepare_cookie_header(server_container)
        trigger_types = read_json(server_container, "/runtime/standalone-trigger-types")["items"]
        configurations = {
            "http": {"method": "POST", "path": f"{fixture}-http", "sourceAccess": "Anonymous"},
            "event": {"eventName": f"{fixture}-event"},
            "timer": {"interval": "PT15S"},
            "cron": {"expression": "*/15 * * * * *", "timezone": "UTC"},
        }
        require(configurations.keys() <= {item["typeKey"] for item in trigger_types}, "Default server trigger catalog is incomplete")
        for kind, configuration in configurations.items():
            print(f"Exercising the {kind} trigger", flush=True)
            receipt["triggers"][kind] = prove_trigger(server_container, kind, configuration, f"{fixture}-{kind}")
        for field in ("deliveryId", "executionId"):
            identifiers = {result[field] for result in receipt["triggers"].values()}
            require(len(identifiers) == len(configurations) and all(identifiers),
                    f"Trigger cases did not yield distinct nonempty {field} values")
        subprocess.run(["node", str(BROWSER_PROOF), SERVER_URL, STUDIO_URL, SERVER_ADDRESS, STUDIO_ADDRESS, str(output)],
                       input=json.dumps({"password": password, "triggers": receipt["triggers"]}), text=True,
                       check=True, timeout=150)
        receipt["studioVerifiedRuns"] = len(receipt["triggers"])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    output = parser.parse_args().output.resolve()
    output.mkdir(parents=True, exist_ok=False)
    receipt = {
        "qualificationSource": os.environ.get("GITHUB_SHA"), "imageSource": IMAGE_SOURCE,
        "workflowSource": os.environ.get("GITHUB_WORKFLOW_SHA"),
        "runId": os.environ.get("GITHUB_RUN_ID"), "runAttempt": os.environ.get("GITHUB_RUN_ATTEMPT"),
        "conclusion": "failure", "triggers": {},
        "reusedEvidence": {
            "server": {
                "artifact": "https://github.com/elsa-workflows/elsa-foundation/actions/runs/47464029931/artifacts/15909165446",
                "sha256": "b8e7f3c06462019cc5d3e9e8170f11dcd45285f457d4b68da074c43e6b774723",
            },
            "studio": {
                "artifact": "https://github.com/elsa-workflows/elsa-foundation/actions/runs/47463886339/artifacts/15909365016",
                "sha256": "48d6d6daa7703f5648d7fe54a059032ce00a38518b1a44ddd4ee851b28ff2231",
            },
            "tasksAndForms": {"scope": "Prior packaged ARM64 SQLite journey", "source": "b9af20f4164ea466a15778a97685c2c840ffd940",
                              "receipt": "https://github.com/elsa-workflows/elsa-foundation/pull/6502#issuecomment-7426934855"},
            "sqlitePostgresqlRestart": {"scope": "Prior ARM64 provider, restart and resume checks", "source": "564dc2c4e139817ea310e42d5cbc758b883dd598",
                                        "receipt": "https://github.com/elsa-workflows/elsa-foundation/pull/6217#issuecomment-7428443143"},
        },
        "unexercised": ["Tasks and Forms authoring and task response journey on the pinned AMD64 pair",
                        "One-time Actor store upgrade, continuity and rollback on a disposable pre-upgrade copy"],
    }
    try:
        qualify(output, receipt)
        receipt["conclusion"] = "success"
    finally:
        (output / "report.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
