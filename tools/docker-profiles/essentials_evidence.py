#!/usr/bin/env python3
"""Exercise a loaded Essentials Server and Studio pair in a browser: the standalone triggers in Development on SQLite,
then Tasks and Forms in Production on PostgreSQL, from the Compose file that docs/try-a-preview.md gives a customer.

Run smoke.py on both images first. It checks their pinned packages and that they start offline from an empty cache.
"""

import argparse
from contextlib import ExitStack, contextmanager
import json
import os
from pathlib import Path
import secrets
import subprocess
import tempfile
import time
from urllib.error import URLError
from urllib.parse import quote, urlencode
from urllib.request import ProxyHandler, build_opener
from uuid import uuid4

from core_pair_signin import disposable_signing_key
from profile_acceptance import actor_activity_completions, publish_and_execute
from plan_core_pair import ROOT, SERVER
from smoke import (
    LOGIN_PATH, COOKIE_DIRECTORY, SHELL_FEATURES, WRITE_LINE, WRITE_LINE_NODE,
    docker, prepare_cookie_header, profile_activity, read_image_file, read_json, request, submit_lean_sequence, wait_ready,
)


SUBNET = "172.30.58.0/24"
SERVER_ADDRESS = "172.30.58.2"
STUDIO_ADDRESS = "172.30.58.3"
DATABASE_ADDRESS = "172.30.58.4"
SERVER_URL = "http://127.0.0.1:13000"
STUDIO_URL = "http://127.0.0.1:14000"
STUDIO_PROFILE = "/studio-profile"
TRIGGERS = "/runtime/standalone-triggers"
PUBLISH_EVENT = "Elsa.PublishEvent"
COMPOSE_FILE = ROOT / SERVER / "essentials/docker-compose.yml"
# The browser reaches the pair as it does in running_pair: through its own loopback relays, on an internal network.
COMPOSE_OVERRIDE = f"""\
services:
  postgres:
    networks: {{default: {{ipv4_address: {DATABASE_ADDRESS}}}}}
  server:
    image: ${{SERVER_IMAGE}}
    pull_policy: never
    ports: !reset []
    networks: {{default: {{ipv4_address: {SERVER_ADDRESS}}}}}
    environment:
      Cors__AllowedOrigins__0: {STUDIO_URL}
      {SHELL_FEATURES}FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__4: {STUDIO_URL}
  studio:
    image: ${{STUDIO_IMAGE}}
    pull_policy: never
    ports: !reset []
    networks: {{default: {{ipv4_address: {STUDIO_ADDRESS}}}}}
    environment:
      Studio__BackendBaseUrl: {SERVER_URL}
networks:
  default:
    internal: true
    ipam: {{config: [{{subnet: {SUBNET}}}]}}
"""
BROWSER_PROOFS = Path(__file__).resolve().parents[1] / "contributor-pair-proof"


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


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


def wait_for_studio(expected, started):
    opener = build_opener(ProxyHandler({}))
    while time.monotonic() - started < 150:
        try:
            with opener.open(f"http://{STUDIO_ADDRESS}:8080/_elsa/studio/modules", timeout=3) as response:
                if sorted(module["id"] for module in json.load(response)["modules"]) == expected:
                    return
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


def studio_modules(studio):
    lock = json.loads(read_image_file(studio, f"{STUDIO_PROFILE}/nuplane.lock.json"))
    return sorted([entry["id"] for entry in lock["packages"]] + ["Elsa.Studio.Backends", "Elsa.Studio.FeatureManagement"])


@contextmanager
def running_pair(server, studio):
    """Start a fresh pair on an internal network and yield the Server container and its admin password."""
    modules = studio_modules(studio)
    password = f"Essentials1!{secrets.token_hex(16)}"
    with tempfile.TemporaryDirectory() as temporary, ExitStack() as stack:
        network = f"essentials-proof-{uuid4().hex[:12]}"
        docker("network", "create", "--internal", "--subnet", SUBNET, network)
        stack.callback(cleanup, "network", "rm", network)
        directory = Path(temporary)
        container, started = start_container(stack, network, SERVER_ADDRESS, "essentials-server", server, {
            "ASPNETCORE_ENVIRONMENT": "Development",
            "Cors__AllowedOrigins__0": STUDIO_URL,
            f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentity__AllowedReturnUrlOrigins__4": STUDIO_URL,
            f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": password,
        }, directory)
        wait_ready(container, started, 150)
        _, started = start_container(stack, network, STUDIO_ADDRESS, "essentials-studio", studio, {
            "ASPNETCORE_ENVIRONMENT": "Development",
            "Studio__BackendBaseUrl": SERVER_URL, "Studio__BackendServerBaseUrl": "http://essentials-server:8080",
        }, directory)
        wait_for_studio(modules, started)
        yield container, password


@contextmanager
def running_compose(server, studio):
    """Start the customer's Compose file with these images and yield the Server container and its admin password."""
    modules = studio_modules(studio)
    project = f"essentials-proof-{uuid4().hex[:12]}"
    settings = {"ELSA_VERSION": "local", "SERVER_IMAGE": server, "STUDIO_IMAGE": studio,
                "ADMIN_PASSWORD": f"Essentials1!{secrets.token_hex(16)}",
                "TOKEN_SIGNING_KEY": disposable_signing_key()}
    settings |= {name: secrets.token_hex(32) for name in (
        "POSTGRES_PASSWORD", "CONTINUATION_SIGNING_KEY", "SECRETS_ENCRYPTION_KEY", "MODULE_MANAGEMENT_KEY")}
    with tempfile.TemporaryDirectory() as temporary, ExitStack() as stack:
        override = Path(temporary) / "override.yml"
        override.write_text(COMPOSE_OVERRIDE, encoding="utf-8")

        def compose(*args):
            subprocess.run(["docker", "compose", "--project-name", project, "--file", COMPOSE_FILE, "--file", override, *args],
                           env=os.environ | settings, check=True, timeout=400)

        stack.callback(compose, "down", "--volumes")
        started = time.monotonic()
        try:
            compose("up", "--detach", "--wait")
            container = docker("ps", "--quiet", "--filter", f"label=com.docker.compose.project={project}",
                               "--filter", "label=com.docker.compose.service=server")
            wait_ready(container, started, 300)
            wait_for_studio(modules, started)
            yield container, settings["ADMIN_PASSWORD"]
        except Exception:
            compose("logs", "--tail", "100")
            raise


def run_browser(proof, output, facts, timeout):
    subprocess.run(["node", str(BROWSER_PROOFS / proof), SERVER_URL, STUDIO_URL, SERVER_ADDRESS, STUDIO_ADDRESS, str(output)],
                   input=json.dumps(facts), text=True, check=True, timeout=timeout)


def prove_triggers(container, password, output):
    fixture = uuid4().hex[:12]
    docker("exec", container, "mkdir", "-p", "-m", "700", COOKIE_DIRECTORY)
    login = read_json(container, LOGIN_PATH, {"username": "admin", "password": password}, authenticated=False)
    require(login["status"] == "authenticated", "The disposable Server login failed")
    prepare_cookie_header(container)
    trigger_types = read_json(container, "/runtime/standalone-trigger-types")["items"]
    configurations = {
        "http": {"method": "POST", "path": f"{fixture}-http", "sourceAccess": "Anonymous"},
        "event": {"eventName": f"{fixture}-event"},
        "timer": {"interval": "PT15S"},
        "cron": {"expression": "*/15 * * * * *", "timezone": "UTC"},
    }
    require(configurations.keys() <= {item["typeKey"] for item in trigger_types}, "Default server trigger catalog is incomplete")
    triggers = {}
    for kind, configuration in configurations.items():
        print(f"Exercising the {kind} trigger", flush=True)
        triggers[kind] = prove_trigger(container, kind, configuration, f"{fixture}-{kind}")
    (output / "triggers.json").write_text(json.dumps(triggers, indent=2) + "\n", encoding="utf-8")
    for field in ("deliveryId", "executionId"):
        identifiers = {result[field] for result in triggers.values()}
        require(len(identifiers) == len(configurations) and all(identifiers),
                f"Trigger cases did not yield distinct nonempty {field} values")
    run_browser("essentials-evidence.mjs", output, {"password": password, "triggers": triggers}, 150)


def prove_tasks_and_forms(container, password, output):
    run_browser("essentials-composed-tasks.mjs", output, {"password": password}, 360)
    require((output / "tasks-forms.json").is_file(), "The browser did not record its qualification receipt")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("server", help="the loaded elsa-essentials-host image")
    parser.add_argument("studio", help="the loaded elsa-studio image")
    parser.add_argument("output", type=Path, help="new directory for receipts and screenshots")
    args = parser.parse_args()
    for name, running, prove in (("triggers", running_pair, prove_triggers),
                                 ("tasks-forms", running_compose, prove_tasks_and_forms)):
        output = args.output.resolve() / name
        output.mkdir(parents=True)
        with running(args.server, args.studio) as (container, password):
            prove(container, password, output)
        print(f"Passed: {name}", flush=True)


if __name__ == "__main__":
    main()
