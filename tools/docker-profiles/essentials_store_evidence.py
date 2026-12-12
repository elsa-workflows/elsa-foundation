"""One #5800 SQLite upgrade and snapshot rollback on disposable Essentials data."""

from contextlib import closing, contextmanager
import hashlib
import json
from pathlib import Path
import shutil
import sqlite3
import tempfile
import time
from urllib.parse import quote
from uuid import uuid4

from profile_acceptance import ProfileRequestError, execute
from smoke import docker, profile_activity, read_json, submit_lean_sequence


PRIOR = (3, 38, 1)
CURRENT = (3, 39, 1)
PRIOR_DEFINITIONS = (2, 40, 0)
CURRENT_DEFINITIONS = (2, 40, 24)
KERNEL_DB = "elsa-kernel.db"
SQLITE_FILES = ("elsa-essentials.db", KERNEL_DB)
EVENT = "Elsa.Activities.Primitives.Activities.Event"
PUBLISH_EVENT = "Elsa.Activities.Primitives.Activities.PublishEvent"
HISTORY_FIELDS = ("name", "executableNodeId", "activityExecutionId", "historyEventId", "physicalCommitId", "sequence")
# The pinned predecessor was released before the activity catalog adopted short keys.
PREDECESSOR_WRITE_LINE = "Elsa.Activities.Primitives.Activities.WriteLine"
PREDECESSOR_SEQUENCE = "Elsa.Activities.Sequence.Activities.Sequence"
TERMINAL_SUCCESS = ("Completed", "Finished")


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


@contextmanager
def open_stopped_actor_database(data):
    # No SQLite connection (including sidecar creation) ever touches the stopped store.
    # Read a private copy of just the Actor database and WAL with normal WAL semantics.
    # Do not use immutable=1: it can miss committed data that has not checkpointed.
    with tempfile.TemporaryDirectory(prefix="actor-metadata-", dir=data.parent) as scratch:
        database = Path(scratch) / KERNEL_DB
        shutil.copyfile(data / KERNEL_DB, database)
        wal = f"{KERNEL_DB}-wal"
        if (data / wal).is_file():
            shutil.copyfile(data / wal, Path(scratch) / wal)
        with closing(sqlite3.connect(f"{database.as_uri()}?mode=ro", uri=True)) as connection:
            yield connection


def read_actor_store_markers(connection):
    markers = {"format": None, "definitions": None}
    names = {1: "format", 2: "definitions"}
    for marker_id, *values in connection.execute('''
        SELECT "Id", "StoreSchema", "MessageProtocol", "JournalCodec"
        FROM "KernelStoreVersions" WHERE "Id" IN (1, 2)
    '''):
        if marker_id not in names or any(type(value) is not int or not -(2**31) <= value < 2**31 for value in values):
            raise ValueError("Invalid Actor store marker")
        markers[names[marker_id]] = tuple(values)
    return markers


def read_stopped_store_markers(data):
    """Return the two Actor marker tuples (None for an absent row) from a stopped fixture."""
    with open_stopped_actor_database(data) as connection:
        return read_actor_store_markers(connection)


def wait_for_no_owners(data, expected_format, expected_definitions):
    started = time.monotonic()
    require((data / KERNEL_DB).is_file(), "The Actor fixture database is missing")
    with open_stopped_actor_database(data) as connection:
        markers = read_actor_store_markers(connection)
        actual_format, actual_definitions = markers["format"], markers["definitions"]
        require(actual_format is not None and actual_definitions is not None, "Expected both shipped Actor marker rows")
        require(actual_format == expected_format, f"Expected Actor format {expected_format}, observed {actual_format}")
        require(actual_definitions == expected_definitions,
                f"Expected Actor definitions {expected_definitions}, observed {actual_definitions}")
        while time.monotonic() - started < 120:
            live, = connection.execute('''
                SELECT COUNT(*) FROM "Nodes"
                WHERE "LeaseUntil" >= CAST((julianday('now') - 2440587.5) * 86400000 AS INTEGER)
            ''').fetchone()
            if live == 0:
                return {**markers, "liveOwnerLeases": live, "leaseWaitSeconds": round(time.monotonic() - started, 3)}
            time.sleep(0.25)
    raise RuntimeError("Stopped Actor owner leases did not expire within 120s")


def data_manifest(data):
    entries = []
    for path in sorted(data.rglob("*")):
        relative = path.relative_to(data).as_posix()
        require(not path.is_symlink(), "The disposable SQLite data directory contains an unexpected symlink")
        if path.is_dir():
            entries.append([relative, "directory"])
        else:
            require(path.is_file(), "The disposable SQLite data directory contains a non-file entry")
            digest = hashlib.sha256()
            with path.open("rb") as file:
                for block in iter(lambda: file.read(65536), b""):
                    digest.update(block)
            entries.append([relative, path.stat().st_size, digest.hexdigest()])
    require(all(any(entry[0] == name and len(entry) == 3 and entry[1] > 0 for entry in entries) for name in SQLITE_FILES),
            "The witness did not persist both the module and Actor database files")
    return entries


def copy_snapshot(original, clone, manifest):
    # The driver launches the non-root image with a writable bind for each distinct clone.
    # Do not keep host UID/mode in the manifest; path, type, and bytes are the rollback contract.
    shutil.copytree(original, clone, copy_function=shutil.copyfile)
    require(data_manifest(clone) == manifest, "Snapshot copy bytes differ from the stopped original store")


def seal_manifest(manifest):
    # Export an aggregate only; no store contents or single-file digests are part of the receipt.
    payload = json.dumps(manifest, separators=(",", ":")).encode("utf-8")
    return {"sha256": hashlib.sha256(payload).hexdigest(), "files": sum(len(item) == 3 for item in manifest)}


def publish_predecessor(container, name, activities):
    definition, version = submit_lean_sequence(container, name, activities, sequence_type=PREDECESSOR_SEQUENCE)
    publication = read_json(container, f"/publishing/workflows/{quote(version, safe='')}/publish", {})
    return {"definitionId": definition, "definitionVersionId": version, "artifactId": publication["artifactId"],
            "sourceReferenceId": publication["sourceReferenceId"]}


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
                f"The retained Actor workflow did not execute {node} exactly once on this snapshot branch")
    require(completed["history"][:len(before["history"])] == before["history"],
            "Resumption rewrote the pre-stop committed Actor History")
    wait_end, = events_for(completed, "event-wait", "ActivityCompleted")
    wait_start, = events_for(before, "event-wait", "ActivityStarted")
    require(wait_end["activityExecutionId"] == wait_start["activityExecutionId"],
            "The Event completed a different invocation from the pre-stop wait")
    require(docker("logs", container).splitlines().count(marker) == 1,
            "The resumed workflow did not emit exactly one post-wait marker")
    return {"publisher": production, "resumed": completed, "observedMarker": marker, "markerCount": 1}


def prove_store_upgrade(start_server, receipt, *, work):
    """Use separate, byte-verified copies of the stopped predecessor; export evidence only in the receipt."""
    original, upgraded, rolled_back = (Path(work) / name for name in ("original", "upgraded", "rollback"))
    original.mkdir()
    label = f"essentials-upgrade-{uuid4().hex[:12]}"
    event, marker = f"{label}-event", f"{label}-completed"
    receipt["route"] = "docs/user-tasks.md#upgrading-an-actor-store (SQLite module and Actor stores)"
    receipt["hostMode"] = "Development with the images' default ephemeral identity token stores"
    receipt["fixtureProvenance"] = {
        "predecessorDurability": "ef70e5acd7fa8b07cfad4a6c0ca9a229a039f20a:e2e-tests/durability/_DurabilityCommon.ps1",
        "candidateStoreFormat": "0b9f17566babe074e2ea7b3619d3cb7911b1f601:essentials/tests/ActorFoundation/Native/Run/UserTaskWaitFormatChecks.cs",
        "runtimeStimulus": "An ordinary saved Publish Event workflow, with no external services or start trigger configured",
    }
    with start_server("predecessor", original) as container:
        fixture = publish_predecessor(container, label, [
            profile_activity(container, PREDECESSOR_WRITE_LINE, "before", {"text": f"{label}-entered"}),
            profile_activity(container, EVENT, "event-wait", {"EventName": event, "CanStartWorkflow": False}),
            profile_activity(container, PREDECESSOR_WRITE_LINE, "after", {"text": marker}),
        ])
        producer = publish_predecessor(container, f"{label}-publisher", [
            profile_activity(container, PUBLISH_EVENT, "publish-event", {"EventName": event, "Payload": {"resumeFixture": True}}),
        ])
        run = read_json(container, f"/runtime/workflows/executables/{quote(fixture['artifactId'], safe='')}/execute", {
            "sourceReferenceId": fixture["sourceReferenceId"],
        })
        fixture["workflowExecutionId"] = run["workflowExecutionId"]
        before = poll_run(container, fixture, is_waiting, "The predecessor did not commit the authored mid-flow Event wait")
        require(marker not in docker("logs", container).splitlines(), "The predecessor ran past the wait before the cut")
        receipt.update({"fixture": fixture, "publisherFixture": producer, "before": before})

    receipt["predecessorStore"] = wait_for_no_owners(original, PRIOR, PRIOR_DEFINITIONS)
    manifest = data_manifest(original)
    receipt["originalSnapshot"] = seal_manifest(manifest)
    copy_snapshot(original, upgraded, manifest)
    copy_snapshot(original, rolled_back, manifest)
    receipt["bothCopiesEqualOriginalBeforeUse"] = True

    startup_diagnostics = {}
    receipt["upgrade"] = {"startupDiagnostics": startup_diagnostics}
    with start_server("server", upgraded, upgrade=True, startup_diagnostics=startup_diagnostics) as container:
        receipt["upgrade"]["oneTimeStartup"] = require_same_wait(before, inspect_run(container, fixture))
    if not startup_diagnostics:
        del receipt["upgrade"]["startupDiagnostics"]
    receipt["upgrade"]["storeAfterOneTimeStartup"] = wait_for_no_owners(upgraded, CURRENT, CURRENT_DEFINITIONS)

    with start_server("server", upgraded) as container:
        receipt["upgrade"]["ordinaryRestartWithoutUpgradeSetting"] = require_same_wait(before, inspect_run(container, fixture))
        receipt["upgrade"].update(resume_wait(container, fixture, before, producer, marker))
    receipt["upgrade"]["storeAfterResumption"] = wait_for_no_owners(upgraded, CURRENT, CURRENT_DEFINITIONS)

    receipt["rollback"] = {}
    with start_server("predecessor", rolled_back) as container:
        receipt["rollback"]["restoredFromPreUpgradeSnapshot"] = require_same_wait(before, inspect_run(container, fixture))
        receipt["rollback"].update(resume_wait(container, fixture, before, producer, marker))
    receipt["rollback"]["storeAfterResumption"] = wait_for_no_owners(rolled_back, PRIOR, PRIOR_DEFINITIONS)

    require(data_manifest(original) == manifest, "The original stopped store was modified during upgrade or rollback")
    receipt["originalSnapshotUnchanged"] = True
    receipt["limit"] = "Rollback restores the pre-upgrade snapshot with its matching earlier image; it is not an in-place downgrade."
