#!/usr/bin/env python3
"""Exercise one immutable server image through its authenticated workflow API."""

import argparse
import base64
import copy
import json
import os
from pathlib import Path
import re
import secrets
import subprocess
import sys
import tempfile
import time
from urllib.parse import urlencode
from uuid import uuid4

from profile_acceptance import (
    ProfileRequestError, activity_completions,
    verify_converted_workflows, verify_secret_store, verify_variant,
)


ESSENTIALS = "essentials"
ESSENTIALS_PRESETS = Path(__file__).resolve().parents[2] / "docker/profiles/essentials/presets"
POSTGRES_IMAGE = "postgres:17-alpine"
SHELL_FEATURES = "CShells__Shells__default__Features__"
POSTGRES_ENGINE_CONNECTION = f"{SHELL_FEATURES}WorkflowsRuntimeHosting__ConnectionString"
RECOVERY_KEY = "WorkflowsRuntimeArtifactsEntityFrameworkCorePersistence__RecoveryContinuationSigningKey"
SMOKE_TLS_DIRECTORY = "/run/elsa-smoke-tls"
PACKAGES_DIRECTORY = "/run/elsa-smoke-packages"
CORE = "core"
# The image below the profiles. It downloads its packages.
FOUNDATION = "foundation"
ENGINE_PROFILES = {ESSENTIALS, "elsa3-import", CORE, FOUNDATION}
WRITE_LINE = "Elsa.WriteLine"
WRITE_LINE_NODE = "write-line"
LOGIN_PATH = "/_elsa/identity/login"
IDENTITY_BOOTSTRAP_PATH = "/_elsa/identity/bootstrap"
IDENTITY_SESSION_PATH = "/_elsa/identity/session"
# The local sign-in provider id and kind the ASP.NET Core Identity feature advertises through bootstrap.
LOCAL_IDENTITY_PROVIDER = "aspnetcore-identity"
LOCAL_IDENTITY_KIND = "password"
# The baked Core lock must carry the Identity API and token issuer its matching Studio uses (#6619).
CORE_REQUIRED_PACKAGES = ("elsa.foundation.identity.api", "elsa.foundation.identity.openiddict")
COOKIE_DIRECTORY = "/tmp/elsa-profile-smoke"
COOKIE_JAR = f"{COOKIE_DIRECTORY}/cookies"
COOKIE_HEADER = f"{COOKIE_DIRECTORY}/cookie-header"
OPTIONAL_TRIGGER_TYPES = {"http": ("http",), "cron": ("cron", "timer")}
OPTIONAL_TRIGGER_ACTIVITIES = {
    "http": "Elsa.HttpEndpoint",
    "cron": "Elsa.Cron",
    "timer": "Elsa.Timer",
}
STANDALONE_TRIGGER_CAPABILITY = "elsa.api.standalone-triggers"
HTTP_ENDPOINTS_CAPABILITY = "elsa.http.workflow-endpoints"
USER_TASKS_CAPABILITY = "elsa.api.user-tasks"
EXPRESSIONS_CAPABILITY = "elsa.api.expressions"
# The type JavaScriptExpressionDescriptor registers and /expressions/descriptors lists.
JAVASCRIPT_EXPRESSION = "JavaScript"
RUN_JAVASCRIPT = "Elsa.RunJavaScript"
CREATE_USER_TASK = "Elsa.CreateUserTask"
# A capability id or link relation naming User Tasks or Forms, and an activity type key naming either.
USER_TASK_OR_FORM_NAME = re.compile(r"(?<![a-z])(user-tasks?|forms?)(?![a-z])")
USER_TASK_OR_FORM_TYPE = re.compile(r"UserTask|\bForms?\b")
ALL_OPTIONAL_TRIGGER_TYPES = [kind for family in OPTIONAL_TRIGGER_TYPES.values() for kind in family]


def docker(*args, input_text=None, strip=True):
    output = subprocess.run(
        ["docker", *args], input=input_text, capture_output=True, text=True, check=True,
    ).stdout
    return output.strip() if strip else output


def request(container, path, data=None, *, method=None, authenticated=True, header_file=COOKIE_HEADER):
    # Send the session cookie only to the same loopback origin used for sign-in.
    script = '''path=$1; shift
if [ -n "${ELSA_PROFILE_SMOKE_HTTPS:-}" ]; then
    exec curl --cacert /run/elsa-smoke-tls/cert.pem "$@" "https://127.0.0.1:8443$path"
fi
exec curl "$@" "http://127.0.0.1:8080$path"'''
    args = ["exec", "-i", container, "sh", "-ec", script, "sh", path, "-sS", "--max-time", "5",
            "-w", "\n%{http_code}"]
    if method:
        args.extend(["-X", method])
    if authenticated:
        args.extend(["-H", f"@{header_file}"])
    elif path == LOGIN_PATH:
        args.extend(["-c", COOKIE_JAR])
    if data is not None:
        args.extend(["-H", "Content-Type: application/json", "--data-binary", "@-"])
    response = docker(*args, input_text=json.dumps(data) if data is not None else None, strip=False)
    body, status = response.rsplit("\n", 1)
    return int(status), body


def read_json(container, path, data=None, *, authenticated=True):
    status, body = request(container, path, data, authenticated=authenticated)
    if not 200 <= status < 300:
        raise ProfileRequestError(path, status, body)
    return json.loads(body)


def wait_ready(container, started, timeout):
    last_response = "no HTTP response"
    while time.monotonic() - started < timeout:
        try:
            status, body = request(container, "/health/ready", authenticated=False)
            if status == 200:
                return round(time.monotonic() - started, 3), json.loads(body)
            last_response = f"HTTP {status}: {body}"
        except subprocess.CalledProcessError:
            if docker("inspect", "--format", "{{.State.Running}}", container) != "true":
                raise RuntimeError("The container exited before readiness") from None
        time.sleep(0.2)
    raise RuntimeError(f"/health/ready did not return HTTP 200 within {timeout}s ({last_response})")


def matching_activities(container, type_key):
    query = urlencode({"search": type_key})
    items = read_json(container, f"/design/activities/definitions?{query}")["items"]
    return [item["definition"] for item in items if item["definition"]["activityTypeKey"] == type_key]


def prepare_cookie_header(container):
    # libcurl 8.5 omits chunks when a session cookie exceeds 8190 bytes. Keep the complete
    # header in the container and send it only to the same loopback HTTP origin as the login.
    script = r'''umask 077
awk -v now="$3" -v https="${ELSA_PROFILE_SMOKE_HTTPS:-}" -F '\t' '
    BEGIN { printf "Cookie: " }
    NF == 7 && ($1 == "127.0.0.1" || $1 == "#HttpOnly_127.0.0.1") &&
      $3 == "/" && ($4 == "FALSE" || https == 1) && ($5 == 0 || $5 > now) {
        printf "%s%s=%s", separator, $6, $7
        separator = "; "
    }
    END { if (separator == "") exit 1; printf "\n" }
' "$1" > "$2"'''
    docker("exec", container, "sh", "-ec", script, "sh", COOKIE_JAR, COOKIE_HEADER, str(int(time.time())))


def authenticate(container, args):
    path = "/design/activities/definitions"
    unauthenticated_status, _ = request(container, path, authenticated=False)
    if unauthenticated_status != 401:
        raise RuntimeError(f"Unauthenticated {path} returned HTTP {unauthenticated_status}")
    docker("exec", container, "mkdir", "-p", "-m", "700", COOKIE_DIRECTORY)
    login = read_json(container, LOGIN_PATH, {"username": args.username, "password": args.password}, authenticated=False)
    if login["status"] != "authenticated":
        raise RuntimeError(f"Identity did not report an authenticated session: {login['status']}")
    prepare_cookie_header(container)
    return unauthenticated_status, login["status"]


def write_header(container, file_name, value):
    path = f"{COOKIE_DIRECTORY}/{file_name}"
    docker("exec", "-i", container, "sh", "-ec", 'umask 077; cat > "$1"', "sh", path, input_text=value + "\n")
    return path


def verify_token_exchange(container):
    token_path = "/_elsa/identity/token"
    if request(container, token_path, authenticated=False)[0] != 401:
        raise RuntimeError("Token exchange must require a signed-in session")
    access_token = read_json(container, token_path)["accessToken"]
    bearer = write_header(container, "bearer-header", f"Authorization: Bearer {access_token}")
    if request(container, "/design/activities/definitions", header_file=bearer)[0] != 200:
        raise RuntimeError("The token issued by this host was refused by its protected workflow API")
    return {"tokenExchange": "verified", "bearerAuthorization": "verified"}


def verify_curated_profile(container, args):
    identity = verify_token_exchange(container)
    registry = "/_elsa/module-management/registry"
    if request(container, registry, authenticated=False)[0] != 401:
        raise RuntimeError("The module registry must challenge requests missing the configured management key")
    management = write_header(container, "management-header", f"X-Elsa-Module-Management-Key: {args.management_key}")
    status, body = request(container, registry, header_file=management)
    if status != 200:
        raise RuntimeError(f"The module registry returned HTTP {status}")
    feeds = [feed["name"] for feed in json.loads(body)["feeds"]]
    if feeds != ["local-packages", "profile-packages"]:
        raise RuntimeError(f"The writable registry feed must precede the baked package cache: {feeds}")

    origin = "http://localhost:5089"
    headers = docker("exec", container, "curl", "-fsS", "--max-time", "5", "-X", "OPTIONS",
                     "-D", "-", "-o", "/dev/null", "-H", f"Origin: {origin}",
                     "-H", "Access-Control-Request-Method: GET",
                     "http://127.0.0.1:8080/design/activities/definitions").lower()
    if f"access-control-allow-origin: {origin}" not in headers.splitlines():
        raise RuntimeError(f"CORS preflight for {origin} was refused")

    user_tasks = next((item for item in read_json(container, "/capabilities")["capabilities"]
                       if item["id"] == "elsa.api.user-tasks"), None)
    required_links = {"tasks", "form-definitions", "publish-form", "targets", "complete"}
    if user_tasks is None or not required_links.issubset(link["rel"] for link in user_tasks["links"]):
        raise RuntimeError("Curated Essentials omitted User Tasks and Forms capability links")
    if not matching_activities(container, CREATE_USER_TASK):
        raise RuntimeError("Curated Essentials omitted Create User Task from the activity catalog")

    return {**identity, "corsOrigin": origin, "registryFeeds": feeds,
            "userTaskLinks": sorted(required_links),
            "secrets": verify_secret_store(lambda path, data=None: read_json(container, path, data))}


def verify_workflow_history(container, instance, execution, version, publication, *, scheduled=False):
    def request_json(path):
        return read_json(container, path)

    source_reference_id = None if scheduled else publication["sourceReferenceId"]
    completed = activity_completions(
        request_json, instance, execution, publication["artifactId"], source_reference_id, version)
    write_line = [item for item in completed if item["executableNodeId"] == WRITE_LINE_NODE]
    if len(write_line) != 1:
        raise RuntimeError(f"The engine History did not contain the committed WriteLine activity: {completed}")
    return write_line[0]["historyEventId"]


def write_line_text(variant, marker):
    """The WriteLine text input and the log line it must produce. Core computes the line with JavaScript."""
    if variant == CORE:
        return {"value": f'"{marker}-" + (6 * 7)', "expressionType": JAVASCRIPT_EXPRESSION}, f"{marker}-42"
    return {"value": marker, "expressionType": "Literal"}, marker


def run_workflow(container, args):
    unauthenticated_status, login_status = authenticate(container, args)
    for type_key in args.expect_activity:
        if not matching_activities(container, type_key):
            raise RuntimeError(f"Expected activity missing from the catalog: {type_key}")
    for type_key in args.omit_activity:
        if matching_activities(container, type_key):
            raise RuntimeError(f"Omitted activity still appears in the catalog: {type_key}")

    trigger_types = None
    if args.expect_trigger or args.omit_trigger:
        path = "/runtime/standalone-trigger-types"
        status, body = request(container, path)
        if (status == 404 and not args.expect_trigger and all(
                item["id"] != STANDALONE_TRIGGER_CAPABILITY
                for item in read_json(container, "/capabilities")["capabilities"])):
            trigger_types = []
        elif 200 <= status < 300:
            trigger_types = sorted({item["typeKey"] for item in json.loads(body)["items"]})
        else:
            raise ProfileRequestError(path, status, body)
        if set(args.expect_trigger).difference(trigger_types) or set(args.omit_trigger).intersection(trigger_types):
            raise RuntimeError(f"Unexpected standalone trigger types: {trigger_types}")

    write_line = matching_activities(container, WRITE_LINE)
    if len(write_line) != 1:
        raise RuntimeError(f"Expected one {WRITE_LINE} definition, found {len(write_line)}")
    marker = f"elsa-profile-smoke-{uuid4().hex}"
    text, output = write_line_text(args.variant, marker)
    submitted = read_json(container, "/design/workflows/definitions/submit", {
        "name": marker,
        "state": {
            "variables": [], "inputs": [], "outputs": [],
            "rootActivity": {
                "nodeId": WRITE_LINE_NODE, "activityVersionId": write_line[0]["headVersionId"],
                "inputs": [{"referenceKey": "text", "value": text}],
                "outputs": [],
            },
        },
    })
    version = submitted["version"]["id"]
    publication = read_json(container, f"/publishing/workflows/{version}/publish", {})
    artifact = publication["artifactId"]
    run = read_json(container, f"/runtime/workflows/executables/{artifact}/execute", {
        "sourceReferenceId": publication["sourceReferenceId"],
    })
    execution = run["workflowExecutionId"]
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        status, body = request(container, f"/runtime/workflows/instances/{execution}")
        if status == 200:
            details = json.loads(body)
            instance = details["instance"]
            if instance["status"] in ("Completed", "Finished"):
                if incident_count(instance) != 0:
                    raise RuntimeError(f"Unexpected workflow incidents: {instance}")
                history_event = None
                if args.variant in ENGINE_PROFILES:
                    history_event = verify_workflow_history(container, instance, execution, version, publication)
                elif instance["activityCount"] < 1:
                    raise RuntimeError(f"Unexpected workflow activity count: {instance}")
                if output not in docker("logs", container).splitlines():
                    raise RuntimeError("WriteLine output was absent from container logs")
                return {
                    "unauthenticatedStatus": unauthenticated_status, "loginStatus": login_status,
                    "executionId": execution, "workflowStatus": instance["status"], "output": output,
                    **({"outputExpressionType": text["expressionType"]} if args.variant == CORE else {}),
                    "standaloneTriggerTypes": trigger_types,
                    **({"activityHistoryEventId": history_event} if history_event is not None else {}),
                }
            if instance["status"] in ("Faulted", "Cancelled"):
                raise RuntimeError(f"Workflow did not complete: {details}")
        elif status != 404:
            raise RuntimeError(f"Runtime instance returned HTTP {status}: {body}")
        time.sleep(0.25)
    raise RuntimeError(f"Workflow {execution} did not complete within 30s")


def incident_count(instance):
    """Return a run's counted incidents. A host that counts none, such as the engine host, reports null (#6211)."""
    count = instance.get("incidentCount")
    return 0 if count is None else count


def profile_activity(container, type_key, node_id, inputs=None, structure=None):
    definition, = matching_activities(container, type_key)
    return {"nodeId": node_id, "activityVersionId": definition["headVersionId"],
            "inputs": [{"referenceKey": key, "value": {"value": value, "expressionType": "Literal"}}
                       for key, value in (inputs or {}).items()],
            "outputs": [], "structure": structure}


def submit_lean_sequence(container, name, activities):
    root = profile_activity(container, "Elsa.Sequence", "root",
                            structure={"kind": "elsa.sequence.structure", "schemaVersion": "1.0.0",
                                       "payload": {"activities": activities}})
    draft = read_json(container, "/design/workflows/definitions/submit", {
        "name": name, "state": {"rootActivity": root, "variables": [], "inputs": [], "outputs": []},
    })
    version = draft["version"]["id"]
    return draft["definition"]["id"], version


def check_core_profile(capabilities, expression_types, addable_types, all_types, trigger_catalog_status):
    """Hold what one Core server serves to the Core product: JavaScript, and no concrete triggers or User Tasks.

    CAPABILITIES maps /capabilities ids to their entries. ADDABLE_TYPES are the Addable catalog's type keys, and
    ALL_TYPES maps each type key of the All catalog to whether it is available. Create User Task is a primitive
    activity, so the All catalog lists it, unavailable, when the host serves no User Tasks.
    """
    expressions = capabilities.get(EXPRESSIONS_CAPABILITY)
    if expressions is None or "expression-descriptors" not in {link["rel"] for link in expressions["links"]}:
        raise RuntimeError("Core did not advertise the expression descriptors")
    if JAVASCRIPT_EXPRESSION not in expression_types:
        raise RuntimeError(f"Core did not list the JavaScript expression type: {sorted(expression_types)}")
    if RUN_JAVASCRIPT not in addable_types:
        raise RuntimeError(f"Core did not offer {RUN_JAVASCRIPT} in the addable catalog")

    trigger_capabilities = sorted({STANDALONE_TRIGGER_CAPABILITY, HTTP_ENDPOINTS_CAPABILITY}.intersection(capabilities))
    if trigger_capabilities:
        raise RuntimeError(f"Core advertised trigger capabilities: {trigger_capabilities}")
    if trigger_catalog_status != 404:
        raise RuntimeError(f"Core served the standalone trigger catalog with HTTP {trigger_catalog_status}")
    triggers = sorted(type_key for type_key in OPTIONAL_TRIGGER_ACTIVITIES.values()
                      if type_key in addable_types or type_key in all_types)
    if triggers:
        raise RuntimeError(f"Core lists concrete trigger activities: {triggers}")

    design = capabilities.get("elsa.api.workflow-design")
    if design is not None and any(link["rel"] == "workflow-templates" for link in design["links"]):
        raise RuntimeError("Core advertised the workflow template catalog")
    extras = sorted({"elsa.api.elsa3-import", "elsa.api.attention"}.intersection(capabilities))
    if extras:
        raise RuntimeError(f"Core advertised Elsa 3 import or Attention: {extras}")

    named = sorted({capability_id for capability_id in capabilities if USER_TASK_OR_FORM_NAME.search(capability_id)} |
                   {f"{capability_id}#{link['rel']}" for capability_id, capability in capabilities.items()
                    for link in capability["links"] if USER_TASK_OR_FORM_NAME.search(link["rel"])})
    if USER_TASKS_CAPABILITY in capabilities or named:
        raise RuntimeError(f"Core advertised User Tasks or Forms: {named}")
    activities = {type_key for type_key in {*addable_types, *all_types}
                  if type_key == CREATE_USER_TASK or USER_TASK_OR_FORM_TYPE.search(type_key)}
    offered = sorted(type_key for type_key in activities if type_key in addable_types or all_types.get(type_key))
    if offered:
        raise RuntimeError(f"Core offers User Task or Forms activities: {offered}")
    return {"core": {"expressionTypes": sorted(expression_types), "javaScriptActivity": RUN_JAVASCRIPT,
                     "capabilities": sorted(capabilities), "standaloneTriggerCatalog": trigger_catalog_status,
                     "addableActivityCount": len(addable_types), "unavailableUserTaskActivities": sorted(activities)}}


def verify_core_profile(container):
    capabilities = {value["id"]: value for value in read_json(container, "/capabilities")["capabilities"]}
    expression_types = {value["type"] for value in read_json(container, "/expressions/descriptors")["items"]}
    catalogs = {availability: {value["activityTypeKey"]: value["available"] for value in read_json(
        container, f"/design/activities/catalog?availability={availability}")["activities"]}
        for availability in ("Addable", "All")}
    status, _ = request(container, "/runtime/standalone-trigger-types")
    return check_core_profile(capabilities, expression_types, set(catalogs["Addable"]), catalogs["All"], status)


def check_core_sign_in(bootstrap, anonymous_session, signed_in_session):
    """Hold what the Studio needs from the Server to sign in (#6619).

    Studio reads /_elsa/identity/bootstrap, signs in with its default enabled provider (else the first enabled one)
    through that provider's challenge, then reads /_elsa/identity/session. Core serves the local password provider,
    so bootstrap must discover it with the login page as its challenge, and the session must follow the sign-in.
    """
    providers = bootstrap.get("providers") if isinstance(bootstrap, dict) else None
    if not isinstance(providers, list):
        raise RuntimeError("Core identity bootstrap did not list its providers")
    provider = next((item for item in providers if item.get("enabled") and item.get("isDefault")), None) or next(
        (item for item in providers if item.get("enabled")), None)
    if provider is None:
        raise RuntimeError("Core identity bootstrap listed no enabled sign-in provider")
    if (provider.get("id"), provider.get("kind")) != (LOCAL_IDENTITY_PROVIDER, LOCAL_IDENTITY_KIND):
        raise RuntimeError(f"Core identity bootstrap did not discover the local sign-in provider: "
                           f"{provider.get('id')} ({provider.get('kind')})")
    challenge = provider.get("challenge") or {}
    if challenge.get("url") != LOGIN_PATH or str(challenge.get("method", "GET")).upper() != "GET":
        raise RuntimeError(f"Core identity bootstrap did not challenge the local login page: {challenge}")
    if anonymous_session.get("status") != "anonymous":
        raise RuntimeError(f"Core identity session was not anonymous before sign-in: {anonymous_session.get('status')}")
    if signed_in_session.get("status") != "authenticated":
        raise RuntimeError(f"Core identity session did not follow the sign-in: {signed_in_session.get('status')}")
    return {"identity": {"bootstrapPath": IDENTITY_BOOTSTRAP_PATH, "provider": provider["id"], "kind": provider["kind"],
                         "default": bool(provider.get("isDefault")), "challengeUrl": challenge["url"],
                         "sessionPath": IDENTITY_SESSION_PATH, "anonymousSession": anonymous_session["status"],
                         "signedInSession": signed_in_session["status"]}}


def verify_core_sign_in(container):
    """Run the Studio sign-in discovery against this Core server, after the smoke has signed in."""
    bootstrap = read_json(container, IDENTITY_BOOTSTRAP_PATH, authenticated=False)
    anonymous = read_json(container, IDENTITY_SESSION_PATH, authenticated=False)
    signed_in = read_json(container, IDENTITY_SESSION_PATH)
    return check_core_sign_in(bootstrap, anonymous, signed_in)


def smoke(args, migrated_directory=None, *, preset=None, network="none", verify_resume=False):
    environment = "Production" if preset else "Development"
    create = ["create", "--pull", "never", "--network", network,
              "-e", f"ASPNETCORE_ENVIRONMENT={environment}"]
    if preset:
        create.extend(["--env-file", str(ESSENTIALS_PRESETS / f"{preset}.env")])
    if args.env_file:
        create.extend(["--env-file", str(args.env_file)])
    if preset:
        create.extend([
            "-e", "ELSA_PROFILE_SMOKE_HTTPS=1",
            "-e", f"{SHELL_FEATURES}FoundationIdentityOpenIddict__SigningKey={args.signing_key}",
            "-e", "ASPNETCORE_URLS=http://+:8080;https://+:8443",
            "-e", f"ASPNETCORE_Kestrel__Certificates__Default__Path={SMOKE_TLS_DIRECTORY}/cert.pem",
            "-e", f"ASPNETCORE_Kestrel__Certificates__Default__KeyPath={SMOKE_TLS_DIRECTORY}/key.pem",
            "-e", f"{SHELL_FEATURES}FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__IsDevelopmentOrDemo=false",
            "--mount", f"type=bind,source={args.tls_directory},target={SMOKE_TLS_DIRECTORY},readonly",
        ])
        if preset != "postgresql":
            create.extend(["-e", "Elsa__Persistence__EntityFramework__Migrate__Policy=AutoMigrate"])
    if args.shells:
        create.extend(["--mount", f"type=bind,source={args.shells.resolve()},target={args.shell_settings},readonly"])
    if args.packages:
        create.extend(["--mount", f"type=bind,source={args.packages.resolve()},target={PACKAGES_DIRECTORY},readonly"])
    if migrated_directory:
        create.extend(["--env-file", str(ESSENTIALS_PRESETS.parent / "converted-workflows.env"),
                       "--mount", f"type=bind,source={migrated_directory},target=/app/migrated,readonly"])
    container = docker(*create, args.image_id)
    completed = False
    try:
        # Check before the first process start. Docker gives every run a new writable layer.
        find_cache = "test -d /app/.nuplane && find /app/.nuplane -type f -print -quit"
        cache_contents = docker("run", "--rm", "--pull", "never", "--network", "none",
                                "--entrypoint", "sh", args.image_id, "-ec", find_cache)
        if cache_contents:
            raise RuntimeError(f"Image contains pre-existing Nuplane state: {cache_contents}")
        started = time.monotonic()
        docker("start", container)
        ready_seconds, readiness = wait_ready(container, started, args.timeout)
        results = {"image": args.image, "imageId": args.image_id, "mountedShells": args.shells is not None,
                   "network": network if network in ("none", "bridge") else "internal", "initialNuplaneCacheEmpty": True,
                   "readySeconds": ready_seconds, "readiness": readiness}
        if preset:
            results["databasePreset"] = preset
        if args.pinned_package_count:
            results["pinnedPackageCount"] = args.pinned_package_count
        if not migrated_directory:
            results.update({"expectedActivities": args.expect_activity, "omittedActivities": args.omit_activity,
                            "expectedTriggerTypes": args.expect_trigger, "omittedTriggerTypes": args.omit_trigger})
        if not args.ready_only:
            try:
                def request_json(path, data=None):
                    return read_json(container, path, data)

                if migrated_directory:
                    unauthenticated_status, login_status = authenticate(container, args)
                    results.update({"unauthenticatedStatus": unauthenticated_status, "loginStatus": login_status})
                    results["convertedWorkflows"] = verify_converted_workflows(request_json, migrated_directory)
                    if args.converted_output not in docker("logs", container):
                        raise RuntimeError(f"The converted workflows did not write '{args.converted_output}'")
                else:
                    results.update(run_workflow(container, args))
                    results.update(verify_variant(args.variant, request_json))
                    if args.variant == ESSENTIALS and not preset:
                        results.update(verify_curated_profile(container, args))
                    if args.variant == CORE:
                        results.update(verify_core_profile(container))
                        results.update(verify_core_sign_in(container))
                lines = docker("logs", container).splitlines()
                for line in lines:
                    if "not available in the runtime feature catalog" in line:
                        raise RuntimeError(line.strip())
                if preset and not migrated_directory:
                    verify_run_after_restart(container, args, results, preset)
                if verify_resume:
                    results["suspendedRunAfterRestart"] = verify_delayed_run_after_restart(container, args)
            except (RuntimeError, KeyError, ValueError, subprocess.CalledProcessError):
                print(json.dumps(results), flush=True)
                raise
        print(json.dumps(results), flush=True)
        completed = True
    finally:
        logs = subprocess.run(["docker", "logs", container], capture_output=True, text=True, check=False)
        try:
            if args.log:
                args.log.write_text(logs.stdout + logs.stderr)
                if not completed:
                    subprocess.run(["docker", "cp", f"{container}:/app/.nuplane/store-state.json",
                                    str(args.log.with_suffix(".nuplane-state.json"))],
                                   capture_output=True, text=True, check=False)
            elif not completed:
                print(logs.stdout + logs.stderr, file=sys.stderr)
        finally:
            docker("rm", "-f", container)


def verify_run_after_restart(container, args, results, preset):
    started = time.monotonic()
    docker("restart", container)
    wait_ready(container, started, args.timeout)
    authenticate(container, args)
    instance = read_json(container, f"/runtime/workflows/instances/{results['executionId']}")["instance"]
    if instance["status"] != results["workflowStatus"] or incident_count(instance) != 0:
        raise RuntimeError(f"The {preset} preset lost the completed workflow after restart: {instance}")
    event = verify_workflow_history(
        container, instance, results["executionId"], instance["definitionVersionId"], instance)
    if event != results["activityHistoryEventId"]:
        raise RuntimeError(f"The {preset} preset lost the committed engine history event after restart")
    if preset == "sqlite":
        docker("exec", container, "sh", "-ec",
               "test -s /app/data/elsa-essentials.db && test -s /app/data/elsa-engine.db && test -s /app/data/elsa-identity.db")
    else:
        database_files = docker("exec", container, "find", "/app", "-maxdepth", "2", "-name", "*.db", "-print")
        if database_files:
            raise RuntimeError(f"The PostgreSQL preset created SQLite database files: {database_files}")
    results["completedRunAfterRestart"] = "verified"


def verify_delayed_run_after_restart(container, args):
    marker = f"elsa-profile-restart-{uuid4().hex}"
    _, version = submit_lean_sequence(container, marker, [
        profile_activity(container, "Elsa.Delay", "delay", {"Duration": "00:00:20"}),
        profile_activity(container, WRITE_LINE, WRITE_LINE_NODE, {"text": marker}),
    ])
    publication = read_json(container, f"/publishing/workflows/{version}/publish", {})
    started = time.monotonic()
    execution = read_json(container, f"/runtime/workflows/executables/{publication['artifactId']}/execute", {
        "sourceReferenceId": publication["sourceReferenceId"],
    })["workflowExecutionId"]
    path = f"/runtime/workflows/instances/{execution}"
    observed = None
    while time.monotonic() - started < 16:
        status, body = request(container, path)
        if status == 200:
            instance = json.loads(body)["instance"]
            observed = (instance["status"], instance.get("subStatus"), instance["incidentCount"])
            if instance["status"] in ("Completed", "Finished", "Faulted", "Cancelled"):
                raise RuntimeError(f"The delayed workflow ended before restart: {observed}")
            # A pending durable timer can project as Running. Require a committed
            # Delay start and no Delay completion before the server stops.
            history = read_json(container, f"{path}/history")
            events = {event["name"] for event in history["items"]
                      if event["executableNodeId"] == "delay"}
            if "ActivityStarted" in events and "ActivityCompleted" not in events:
                break
        elif status != 404:
            raise RuntimeError(f"Could not inspect delayed workflow: HTTP {status}: {body}")
        time.sleep(0.25)
    else:
        raise RuntimeError(f"The delayed workflow did not suspend: {execution}, last status: {observed}")

    docker("stop", "--time", "3", container)
    if time.monotonic() - started >= 20:
        raise RuntimeError("The restart probe did not stop the server before the delay elapsed")
    started = time.monotonic()
    docker("start", container)
    wait_ready(container, started, args.timeout)
    authenticate(container, args)
    deadline = time.monotonic() + 35
    while time.monotonic() < deadline:
        instance = read_json(container, path)["instance"]
        if instance["status"] == "Completed" and incident_count(instance) == 0:
            if marker not in docker("logs", container).splitlines():
                raise RuntimeError("WriteLine output after the delay was absent from container logs")
            return verify_workflow_history(container, instance, execution, version, publication)
        if instance["status"] in ("Faulted", "Cancelled") or incident_count(instance) != 0:
            raise RuntimeError(f"The delayed workflow failed after restart: {instance}")
        time.sleep(0.25)
    raise RuntimeError(f"The delayed workflow did not resume after restart: {execution}")


def verify_essentials_presets(args, directory):
    args.tls_directory = directory / "tls"
    args.tls_directory.mkdir()
    cert, key = (args.tls_directory / filename for filename in ("cert.pem", "key.pem"))
    subprocess.run(["openssl", "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "1",
                    "-subj", "/CN=127.0.0.1", "-addext", "subjectAltName=IP:127.0.0.1",
                    "-out", str(cert), "-keyout", str(key)], capture_output=True, check=True)
    # The fixture directory is private on the host. The container user reads the TLS key through a read-only mount.
    key.chmod(0o644)
    signing_key = subprocess.check_output(
        ["openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER", "-in", str(key)])
    args.signing_key = base64.b64encode(signing_key).decode("ascii")
    sqlite = copy.copy(args)
    if args.log:
        sqlite.log = args.log.with_suffix(".sqlite.log")
    smoke(sqlite, preset="sqlite", verify_resume=True)
    verify_postgres_preset(args, directory)


def verify_postgres_preset(args, directory):
    if subprocess.run(["docker", "image", "inspect", POSTGRES_IMAGE], capture_output=True).returncode:
        docker("pull", POSTGRES_IMAGE)
    password = secrets.token_hex(24)
    network = docker("network", "create", "--internal", f"elsa-profile-smoke-{uuid4().hex}")
    database = None
    try:
        database = docker("create", "--pull", "never", "--network", network, "--network-alias", "postgres",
                          "-e", f"POSTGRES_PASSWORD={password}", POSTGRES_IMAGE)
        docker("start", database)
        deadline = time.monotonic() + args.timeout
        while time.monotonic() < deadline:
            if not subprocess.run(["docker", "exec", database, "pg_isready", "-h", "127.0.0.1", "-U", "postgres",
                                   "-d", "postgres"], capture_output=True).returncode:
                break
            time.sleep(0.25)
        else:
            raise RuntimeError("PostgreSQL did not become ready for the Essentials preset")
        def connection(database_name):
            return f"Host=postgres;Database={database_name};Username=postgres;Password={password}"

        module_database, engine_database = "elsa_modules", "elsa_engine"
        for name in (module_database, engine_database):
            docker("exec", database, "createdb", "-U", "postgres", name)
        postgres = copy.copy(args)
        postgres.env_file = directory / "postgresql.env"
        postgres.env_file.write_text(args.env_file.read_text() + (
            f"ConnectionStrings__Elsa={connection(module_database)}\n"
            f"{POSTGRES_ENGINE_CONNECTION}={connection(engine_database)}\n"
        ))
        migrate_postgres(args, network, connection(module_database), connection(engine_database))
        if args.log:
            postgres.log = args.log.with_suffix(".postgresql.log")
        smoke(postgres, preset="postgresql", network=network, verify_resume=True)
        if args.log:
            postgres.log = args.log.with_suffix(".converted-workflows.log")
        smoke(postgres, args.converted.resolve(), preset="postgresql", network=network)
        for name in (module_database, engine_database):
            count = docker("exec", database, "psql", "-U", "postgres", "-d", name,
                           "-Atc", "SELECT count(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')")
            if int(count) == 0:
                raise RuntimeError(f"The Essentials preset did not initialize PostgreSQL database {name}")
        token_store = docker("exec", database, "psql", "-U", "postgres", "-d", module_database, "-Atc",
                             """SELECT to_regclass('"Identity"."__EFMigrationsHistory_OpenIddict"') IS NOT NULL""")
        if token_store != "t":
            raise RuntimeError("The PostgreSQL preset did not initialize the durable OpenIddict store")
    finally:
        try:
            if database:
                docker("rm", "-f", "-v", database)
        finally:
            docker("network", "rm", network)


def migrate_postgres(args, network, module_connection, engine_connection):
    """Apply the migrations as docker/profiles/essentials/README.md tells a Production deployment to."""
    docker("run", "--rm", "--pull", "never", "--network", network,
           "-e", f"ELSA_EF_CONNECTION={module_connection}", "-e", f"ELSA_ENGINE_CONNECTION={engine_connection}",
           "--entrypoint", "sh", args.image_id, "-ec", '''
apply="dotnet-elsa persistence apply --host /app --provider PostgreSql --environment PostgreSql"
$apply --restore --all
$apply --modules Engine --connection-env ELSA_ENGINE_CONNECTION''')


def read_image_file(image_id, path):
    return docker("run", "--rm", "--pull", "never", "--network", "none",
                  "--entrypoint", "cat", image_id, path)


def verify_pinned_packages(image_id, allow_add_ons, required_packages=()):
    settings = json.loads(read_image_file(image_id, "/app/appsettings.json"))["Nuplane"]
    feed_name = "profile-packages"
    manifest_path = "/app/profile-desired.json"
    lock_path = "/app/nuplane.lock.json"
    feeds = [{"Name": feed_name, "DirectoryPath": feed_name, "Directory": {"Role": "Cache", "Watch": False}}]
    if allow_add_ons:
        feeds.insert(0, {
            "Name": "local-packages",
            "DirectoryPath": "packages",
            "IncludePatterns": ["*"],
            "Directory": {"Watch": True, "DebounceWindow": "00:00:01"},
        })
    if settings["Setup"]["Feeds"] != feeds:
        raise RuntimeError("Unexpected runtime feeds for the profile")
    if settings["Convergence"]["Manifest"] != {"Enabled": True, "Path": manifest_path}:
        raise RuntimeError("Expected the baked Nuplane desired manifest to be enabled")
    mode = "Enforce" if allow_add_ons else "Strict"
    if settings["LockFile"] != {"Mode": mode, "Path": lock_path, "FailOnHashMismatch": True}:
        raise RuntimeError("Expected Nuplane to enforce the baked archive hashes")
    if settings["FeedResolution"]["OfflineMode"] != (not allow_add_ons):
        raise RuntimeError("Unexpected profile offline policy")
    if settings["Reconciliation"]["StartupFailurePolicy"] != "FailHost":
        raise RuntimeError("Expected startup to fail if package admission fails")
    lock = json.loads(read_image_file(image_id, lock_path))
    verify_framework_copies(image_id, settings, (package["id"] for package in lock["packages"]))
    return verify_manifest(image_id, manifest_path, lock_path, required_packages)


def verify_framework_copies(image_id, settings, package_ids):
    """Refuse a package that loads a second copy of an assembly of the ASP.NET Core framework. Its types aren't the host's."""
    files = docker("run", "--rm", "--pull", "never", "--network", "none", "--entrypoint", "sh", image_id, "-c",
                   "ls /usr/share/dotnet/shared/Microsoft.AspNetCore.App/*/").split()
    # Nuplane itself takes the framework's copy of System.* and Microsoft.Extensions.*.
    framework = {name.removesuffix(".dll") for name in files
                 if name.endswith(".dll") and not name.startswith(("System.", "Microsoft.Extensions."))}
    shared = {assembly["Name"] for assembly in settings["Loading"]["SharedAssemblies"]}
    if copies := framework.intersection(package_ids) - shared:
        raise RuntimeError(f"Nuplane:Loading:SharedAssemblies must name these assemblies of the framework: {sorted(copies)}")


def verify_manifest(image_id, manifest_path, lock_path, required_packages=()):
    lock = json.loads(read_image_file(image_id, lock_path))
    manifest = json.loads(read_image_file(image_id, manifest_path))
    pins = [
        {"id": package["id"], "version": package["version"], "sourceHint": package["feed"]}
        for package in lock["packages"]
    ]
    if not pins or manifest != {"schemaVersion": "1.0", "generatedAtUtc": lock["generatedAt"], "packages": pins}:
        raise RuntimeError("The baked desired manifest differs from the Nuplane lock")
    missing = set(required_packages).difference(package["id"].lower() for package in pins)
    if missing:
        raise RuntimeError(f"The baked lock omits required provider archives: {sorted(missing)}")
    return len(pins)


def verify_foundation_host_without_attention(image_id):
    libraries = json.loads(read_image_file(image_id, "/app/Elsa.Foundation.Host.deps.json"))["libraries"]
    if any(package.split("/", 1)[0].casefold() == "elsa.attention.core" for package in libraries):
        raise RuntimeError("The Foundation host carries Elsa.Attention.Core")


def disposable_signing_key():
    """Return a fresh PKCS#8 RSA key for this private Core smoke fixture."""
    generated = subprocess.run(["openssl", "genpkey", "-algorithm", "RSA", "-pkeyopt", "rsa_keygen_bits:2048"],
                               capture_output=True, check=True)
    encoded = subprocess.run(["openssl", "pkcs8", "-topk8", "-nocrypt", "-outform", "DER"],
                             input=generated.stdout, capture_output=True, check=True)
    return base64.b64encode(encoded.stdout).decode("ascii")


def verify_foundation(args):
    """Start the image with its default configuration in Development, plus the key that every deployment must supply.

    With --packages the host takes the Elsa packages from that folder, so only a run without it proves the Elsa feed.
    """
    nuplane = json.loads(read_image_file(args.image_id, "/app/appsettings.json"))["Nuplane"]
    feeds = nuplane["Setup"]["Feeds"]
    args.pinned_package_count = sum(len(feed["IncludePatterns"]) for feed in feeds)
    verify_framework_copies(args.image_id, nuplane, (pattern.split()[0] for feed in feeds for pattern in feed["IncludePatterns"]))
    versions = json.loads(read_image_file(args.image_id, "/app/package-versions.json"))
    elsa = next(feed["IncludePatterns"] for feed in feeds if feed["Name"] == "elsa-4")
    unlisted = set(elsa) - {f"{package} [{version}]" for package, version in versions.items()}
    if unlisted:
        raise RuntimeError(f"/app/package-versions.json lists other versions than the host downloads: {sorted(unlisted)}")
    docker("run", "--rm", "--pull", "never", "--network", "none", "--entrypoint", "dotnet-elsa", args.image_id,
           "persistence", "--help")
    settings = {f"{SHELL_FEATURES}{RECOVERY_KEY}": secrets.token_hex(32)}
    if args.packages:
        feed = f"Nuplane__Setup__Feeds__{len(feeds)}__"
        settings |= {f"{feed}Name": "smoke-packages", f"{feed}DirectoryPath": PACKAGES_DIRECTORY,
                     f"{feed}Directory__Role": "Cache", f"{feed}Directory__Watch": "false"}
    with tempfile.TemporaryDirectory(prefix="elsa-profile-smoke-") as temporary:
        args.env_file = Path(temporary) / "smoke.env"
        args.env_file.write_text("".join(f"{name}={value}\n" for name, value in settings.items()))
        smoke(args, network="bridge")


def verify_profile(args):
    providers = ("microsoft.entityframeworkcore.sqlite", "npgsql.entityframeworkcore.postgresql") if args.variant == ESSENTIALS else ()
    if args.variant == CORE:
        providers = CORE_REQUIRED_PACKAGES
    args.pinned_package_count = verify_pinned_packages(args.image_id, allow_add_ons=args.variant == ESSENTIALS,
                                                       required_packages=providers)
    with tempfile.TemporaryDirectory(prefix="elsa-profile-smoke-") as temporary:
        directory = Path(temporary)
        args.env_file = directory / "smoke.env"
        args.password = f"Smoke1!{secrets.token_hex(16)}"
        settings = {
            "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword": args.password,
            "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__IsDevelopmentOrDemo": "true",
        }
        settings[RECOVERY_KEY] = secrets.token_hex(32)
        if args.variant == CORE:
            settings["FoundationIdentityOpenIddict__SigningKey"] = disposable_signing_key()
            settings["FoundationIdentityOpenIddict__EncryptionKey"] = secrets.token_hex(32)
        if args.variant == ESSENTIALS:
            settings["Secrets__EncryptionKey"] = secrets.token_hex(32)
        lines = [f"{SHELL_FEATURES}{name}={value}\n" for name, value in settings.items()]
        lines.append("Logging__LogLevel__Microsoft.EntityFrameworkCore.Database.Command=Warning\n")
        if args.variant == ESSENTIALS:
            args.management_key = secrets.token_hex(32)
            lines.append(f"Elsa__ModuleManagement__ApiKey={args.management_key}\n")
        args.env_file.write_text("".join(lines))
        args.env_file.chmod(0o600)

        if args.variant == CORE:
            verify_foundation_host_without_attention(args.image_id)
            # Core installs no trigger activity packages, so no catalog holds their definitions.
            args.expect_activity.append(RUN_JAVASCRIPT)
            args.omit_activity.extend(OPTIONAL_TRIGGER_ACTIVITIES.values())
            args.omit_trigger.extend(ALL_OPTIONAL_TRIGGER_TYPES)
            smoke(args)
            return

        args.expect_trigger.extend(ALL_OPTIONAL_TRIGGER_TYPES)
        smoke(args)
        if args.variant == ESSENTIALS:
            verify_essentials_presets(args, directory)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image", help="locally available image reference")
    parser.add_argument("--env-file", type=Path, help="Docker env file with local test configuration")
    parser.add_argument("--username", default="admin", help="local seeded username")
    parser.add_argument("--variant", choices=(ESSENTIALS, "elsa3-import", CORE, FOUNDATION),
                        help="verify a built image with generated local test configuration")
    parser.add_argument("--packages", type=Path, help="folder with packages that the foundation variant cannot download yet")
    parser.add_argument("--shells", type=Path, help="read-only shells.json override")
    parser.add_argument("--expect-activity", action="append", default=[], help="CLR type key required in the catalog")
    parser.add_argument("--omit-activity", action="append", default=[], help="CLR type key required absent from the catalog")
    parser.add_argument("--expect-trigger", action="append", default=[], help="standalone trigger type required in the catalog")
    parser.add_argument("--omit-trigger", action="append", default=[], help="standalone trigger type required absent from the catalog")
    parser.add_argument("--log", type=Path, help="save the container log, including on failure")
    parser.add_argument("--converted", type=Path, default=ESSENTIALS_PRESETS.parent / "example-migrated",
                        help="migrated/ folder of the Elsa 3 conversion tool to run on the PostgreSQL preset")
    parser.add_argument("--converted-output", default="Hello from the mounted Elsa 4 catalog",
                        help="text the --converted workflows write")
    parser.add_argument("--ready-only", action="store_true", help="measure readiness without running the workflow")
    parser.add_argument("--timeout", type=int, default=120, help="maximum startup wait in seconds")
    args = parser.parse_args()
    if args.variant and (args.env_file or args.shells or args.ready_only):
        parser.error("--variant generates its own test configuration and always runs a workflow")
    if args.packages and args.variant != FOUNDATION:
        parser.error("--packages needs --variant foundation: a profile image carries its packages")
    args.pinned_package_count = 0
    args.password = os.environ.get("ELSA_SMOKE_PASSWORD", "Password123!")
    try:
        image = json.loads(docker("image", "inspect", "--format", "{{json .}}", args.image))
        args.image_id = image["Id"]
        args.shell_settings = "/app/shells.json"
        if args.variant == FOUNDATION:
            verify_foundation(args)
        elif args.variant:
            verify_profile(args)
        else:
            smoke(args)
    except subprocess.CalledProcessError as error:
        parser.exit(1, f"Docker command failed ({error.returncode}): {error.stderr}\n")
    except (RuntimeError, KeyError, ValueError) as error:
        parser.exit(1, f"Smoke test failed: {error}\n")


if __name__ == "__main__":
    main()
