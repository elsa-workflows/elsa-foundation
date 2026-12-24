"""Verify that a published workflow waiting for an Event survives a restart and completes the same wait."""

import time
from urllib.parse import quote

from profile_acceptance import ProfileRequestError, execute
from smoke import docker, read_json


HISTORY_FIELDS = ("name", "executableNodeId", "activityExecutionId", "historyEventId", "physicalCommitId", "sequence")
TERMINAL_SUCCESS = ("Completed", "Finished")


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def inspect_run(container, fixture):
    run = fixture["workflowExecutionId"]
    path = f"/runtime/workflows/instances/{quote(run, safe='')}"
    instance = read_json(container, path)["instance"]
    for key in ("workflowExecutionId", "definitionId", "definitionVersionId", "artifactId", "sourceReferenceId"):
        require(instance.get(key) == fixture[key], f"Actor fixture run changed its {key}")
    require(instance["incidentCount"] in (None, 0), "Actor fixture run reported incidents")
    require(instance["status"] not in ("Faulted", "Cancelled"),
            f"Actor fixture run failed in state {instance['status']}")
    history = read_json(container, f"{path}/history?limit=100")
    require(history["coverage"]["policyId"] == "kernel-activity-journal-v1" and history["scopeComplete"]
            and not history.get("nextContinuationToken"), "Incomplete or unexpected Actor History for the short fixture")
    events = []
    for item in history["items"]:
        require(item["workflowExecutionId"] == run and item["authority"] == "CommittedTransition"
                and item["historyEventId"] and item["physicalCommitId"] and item["sequence"] > 0,
                "Actor fixture history item was not a committed transition for the retained run")
        events.append({key: item[key] for key in HISTORY_FIELDS})
    return {"status": instance["status"], "history": events}


def events_for(observation, node, event):
    return [item for item in observation["history"] if item["executableNodeId"] == node and item["name"] == event]


def is_waiting(observation):
    return (observation["status"] in ("Running", "Suspended")
            and len(events_for(observation, "before", "ActivityCompleted")) == 1
            and len(events_for(observation, "event-wait", "ActivityStarted")) == 1
            and not events_for(observation, "event-wait", "ActivityCompleted")
            and not events_for(observation, "after", "ActivityStarted"))


def poll_run(container, fixture, predicate, reason):
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        try:
            observation = inspect_run(container, fixture)
        except ProfileRequestError as unavailable:
            if unavailable.status != 404:
                raise
        else:
            if predicate(observation):
                return observation
        time.sleep(0.25)
    raise RuntimeError(reason)


def require_same_wait(before, restored):
    # This profile can report Running for a durable Event wait. The retained Actor History,
    # not an operator-suspend status, identifies the exact started Event invocation.
    require(is_waiting(restored) and restored["history"] == before["history"],
            "Restored run did not retain the exact pre-stop Event wait and committed history")
    return restored


def resume_wait(container, fixture, before, producer, marker):
    require(not docker("logs", container).splitlines().count(marker), "Post-wait marker appeared before publishing the Event")
    production = execute(lambda route, data=None: read_json(container, route, data), producer["artifactId"],
                         producer["sourceReferenceId"], producer["definitionVersionId"])
    require("publish-event" in production["executedNodes"], "Saved publisher did not commit Publish Event")
    completed = poll_run(container, fixture, lambda observation: observation["status"] in TERMINAL_SUCCESS,
                         "The retained Actor wait did not complete after the authored Event was published")
    for node in ("before", "event-wait", "after"):
        require(len(events_for(completed, node, "ActivityStarted")) == len(events_for(completed, node, "ActivityCompleted")) == 1,
                f"The retained Actor workflow did not execute {node} exactly once")
    require(completed["history"][:len(before["history"])] == before["history"],
            "Resumption rewrote the pre-stop committed Actor History")
    wait_end, = events_for(completed, "event-wait", "ActivityCompleted")
    wait_start, = events_for(before, "event-wait", "ActivityStarted")
    require(wait_end["activityExecutionId"] == wait_start["activityExecutionId"],
            "The Event completed a different invocation from the pre-stop wait")
    require(docker("logs", container).splitlines().count(marker) == 1,
            "The resumed workflow did not emit exactly one post-wait marker")
    return {"publisher": production, "resumed": completed, "observedMarker": marker, "markerCount": 1}
