"""Exercise the spec 221 published activity Test Run against a disposable Development Workbench.

Usage: python3 test_published_activity_test_run.py http://127.0.0.1:53264
The host must use an isolated content root and the seeded Development identity.
"""

import argparse
import http.cookiejar
import json
import time
import urllib.parse
import urllib.request
from urllib.error import HTTPError
from uuid import uuid4

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("base_url", help="URL of an isolated Development Workbench bound to loopback")
args = parser.parse_args()
endpoint = urllib.parse.urlsplit(args.base_url)
if endpoint.scheme != "http" or endpoint.hostname not in ("127.0.0.1", "::1", "localhost"):
    parser.error("base_url must be a loopback HTTP address")
base = args.base_url.rstrip("/")
session = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))

def call(path, body=None, expected=200):
    req = urllib.request.Request(base + path, data=None if body is None else json.dumps(body).encode(),
        headers={"Content-Type": "application/json"} if body is not None else {})
    try:
        response = session.open(req, timeout=30)
    except HTTPError as error:
        raise AssertionError(f"{path}: HTTP {error.code} {error.read().decode()}") from error
    with response:
        payload = json.load(response)
        assert response.status == expected, (path, response.status, payload)
        return payload

def catalog(type_key):
    page = call("/design/activities/definitions?search=" + urllib.parse.quote(type_key))
    return next(x["definition"]["headVersionId"] for x in page["items"] if x["definition"]["activityTypeKey"] == type_key)

def member(name, ref, nullable=False):
    return {"referenceKey": ref, "name": name, "type": {"alias": "String", "collectionKind": "Single"},
            "isRequired": True, "isNullable": nullable, "storageDriverKey": "elsa.json"}

def publish(draft, revision, head):
    request = {"expectedDraftRevision": revision, "expectedDefinitionHeadVersionId": head}
    preflight = call(f"/design/activities/drafts/{draft}/publication-preflight", request)
    assert preflight["isPublishable"], preflight
    result = call(f"/design/activities/drafts/{draft}/publish", {
        "expectedDraftRevision": preflight["draftRevision"],
        "expectedDefinitionHeadVersionId": preflight["definitionHeadVersionId"],
        "version": preflight["reviewedVersion"], "reviewToken": preflight["reviewToken"],
        "idempotencyKey": str(uuid4())}, 201)
    assert result["status"] == "Applied", result
    return result["outcome"]["definitionVersionId"]

call("/_elsa/identity/login", {"username": "admin", "password": "Password123!"})
if_version = catalog("Elsa.Activities.If.Activities.If")
contract = {"contractSchemaVersion": "1",
            "inputs": [member("Message", "message"), member("Optional text", "optional-text", True)],
            "outputs": [member("Echo", "echo"), member("Generation", "generation"), member("Echo optional", "echo-optional", True)],
            "outcomes": [{"referenceKey": "accepted", "name": "Accepted", "isEmitted": True},
                         {"referenceKey": "declined", "name": "Declined", "isEmitted": True}]}

def provider(generation, condition):
    return {"providerKey": "elsa.activity-graph", "schemaVersion": "2", "payload": {
        "variables": [],
        "rootActivity": {"nodeId": "graph-root", "activityVersionId": if_version,
            "inputs": [{"referenceKey": "Condition", "value": {"value": condition, "expressionType": "Literal"}}],
            "outputs": [], "structure": {"kind": "elsa.if.structure", "schemaVersion": "1.0.0",
                "payload": {"then": None, "else": None}}},
        "outputMappings": [{"outputReferenceKey": "echo", "source": {"syntax": "Input", "value": {"referenceKey": "message"}}},
                           {"outputReferenceKey": "generation", "source": {"syntax": "Literal", "value": generation}},
                           {"outputReferenceKey": "echo-optional", "source": {"syntax": "Input", "value": {"referenceKey": "optional-text"}}}],
        "outcomeMappings": [{"sourceOutcomeReferenceKey": "True", "boundaryOutcomeReferenceKey": "accepted"},
                            {"sourceOutcomeReferenceKey": "False", "boundaryOutcomeReferenceKey": "declined"}]}}

workflow_path = "/design/workflows/definitions"
before = call(workflow_path)
created = call("/design/activities/definitions", {
    "category": "QA", "displayName": f"Published graph witness {uuid4().hex[:8]}",
    "provider": provider("first", True), "contract": contract, "layout": []}, 201)
first_draft = created["draft"]
definition = created["definition"]["definitionId"]
first = publish(first_draft["draftId"], first_draft["revision"], None)
second_draft = call(f"/design/activities/definitions/{definition}/drafts", {
    "provider": provider("second", False), "contract": contract, "layout": []}, 201)
second = publish(second_draft["draftId"], second_draft["revision"], first)
assert first != second

def invoke(version, data):
    route = f"/publishing/activity-versions/{version}/test-runs"
    view = call(route, data, 202)
    assert view["sourceVersionId"] == version, view
    test = view["testRunId"]
    last = view
    for attempt in range(120):
        last = call(f"/publishing/activity-test-runs/{test}")
        if last["resultStatus"] != "Pending":
            break
        assert "outputs" not in last and "outcome" not in last, last
        time.sleep(0.1)
    return route, last

request = {"idempotencyKey": str(uuid4()),
           "inputs": {"message": {"state": "Present", "value": "benign fixture"},
                      "optional-text": {"state": "Present", "value": None}}}
route, view = invoke(first, request)
assert view["status"] == "Completed" and view["resultStatus"] == "Available", view
assert view["outputs"] == {"echo": "benign fixture", "generation": "first", "echo-optional": None}, view
assert view["outcome"] == "Accepted", view
actor, outer = view["workflowExecutionId"], view["outerActivityExecutionId"]
assert actor and outer and actor != view["testRunId"], view
inspection = call(f"/runtime/workflows/instances/{actor}/activity-executions/{outer}")
assert inspection["activityExecutionId"] == outer, inspection
assert call(route, request, 202)["workflowExecutionId"] == actor
assert call(f"{route}/idempotency/{request['idempotencyKey']}")["testRunId"] == view["testRunId"]
print("First exact version completed with declared outputs, mapped outcome, inspectable root and same-key replay.", flush=True)

request["idempotencyKey"] = str(uuid4())
_, newer = invoke(second, request)
assert newer["resultStatus"] == "Available" and newer["outputs"]["generation"] == "second" and newer["outcome"] == "Declined", newer
print("The newer version produced a different output and outcome.", flush=True)

request["idempotencyKey"] = str(uuid4())
request["inputs"]["message"]["value"] = 42
_, invalid = invoke(first, request)
assert invalid["resultStatus"] == "Failed" and invalid["workflowExecutionId"] is None, invalid
assert invalid["failure"]["kind"] == "Validation", invalid
assert invalid["failure"]["diagnostics"][0]["location"]["referenceKey"] == "message", invalid
assert "outputs" not in invalid and "outcome" not in invalid, invalid
print("Invalid declared input rejected before execution.", flush=True)

request["idempotencyKey"] = str(uuid4())
request["inputs"]["message"] = None
_, malformed = invoke(first, request)
assert malformed["resultStatus"] == "Failed" and malformed["workflowExecutionId"] is None, malformed
assert malformed["failure"]["code"] == "activity.test-run.input-state-invalid", malformed
print("A missing input state produced a validation receipt.", flush=True)

after = call(workflow_path)
assert before == after, (before, after)
print("Workflow definitions are unchanged.", flush=True)
