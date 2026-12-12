from contextlib import closing, contextmanager
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import essentials_composed_evidence as evidence
import essentials_store_evidence as store
import smoke


class ComposedDiagnosticsTests(unittest.TestCase):
    def test_classifies_first_activation_failure_without_exporting_exception_text(self):
        logs = """
warn: Some.Other.Service[0]
      Eager activation of shell 'unrelated' failed (attempt 1); trying again in 00:00:01.
warn: Elsa.Foundation.Hosting.EagerShellActivationHostedService[0]
      Eager activation of shell 'default' failed (attempt 1); trying again in 00:00:01.
      System.InvalidOperationException: disposable fixture free text
       ---> Microsoft.Data.Sqlite.SqliteException: SQLite Error 8: 'fixture-only database text'.
warn: Elsa.Foundation.Hosting.EagerShellActivationHostedService[0]
      Eager activation of shell 'default' failed (attempt 2); trying again in 00:00:02.
      Microsoft.Data.Sqlite.SqliteException: SQLite Error 14: 'second attempt'.
"""
        result = evidence.first_activation_failure(logs)
        self.assertEqual(result, {
            "attempt": 1,
            "category": "activation-failed",
            "reason": "sqlite-read-only",
            "exceptionTypes": ["InvalidOperationException", "SqliteException"],
        })
        self.assertNotIn("fixture", json.dumps(result))

    def test_unknown_reason_stops_at_the_next_logger_event(self):
        logs = """
      Eager activation of shell 'default' was refused (attempt 1) and waits for an operator.
      Contoso.UnexpectedException: fixture-only application text
info: unrelated event
      Microsoft.Data.Sqlite.SqliteException: SQLite Error 8: 'unrelated database'.
"""
        self.assertEqual(evidence.first_activation_failure(logs), {
            "attempt": 1, "category": "activation-refused", "reason": "unclassified", "exceptionTypes": [],
        })

    def test_bounds_the_captured_entry_and_classifies_a_fatal_attempt(self):
        log = (b"      Eager activation of shell 'default' failed with a fatal exception on attempt 1; stopping.\n"
               b"      Namespace.SqliteHostLockException: Cannot acquire the SQLite host lock.\n")
        prefix = log.ljust(evidence.ACTIVATION_LOG_BYTES + 1, b" ")
        completed = subprocess.CompletedProcess(args=[], returncode=0, stdout=prefix)
        with patch.object(evidence.subprocess, "run", return_value=completed) as run:
            result = evidence.capture_activation_failure("container")
        command = run.call_args.args[0]
        self.assertIn('head -c "$3"', command[2])
        self.assertEqual(command[-1], str(evidence.ACTIVATION_LOG_BYTES + 1))
        self.assertEqual(result, {
            "attempt": 1, "category": "activation-fatal", "reason": "sqlite-host-lock-unavailable",
            "exceptionTypes": ["SqliteHostLockException"], "logPrefixTruncated": True,
        })

    def test_skips_startup_chatter_larger_than_the_capture_limit(self):
        with tempfile.TemporaryDirectory() as work:
            binary = Path(work) / "docker"
            binary.write_text(r'''#!/bin/sh
printf '%s\n' "Eager activation of shell 'default' started."
printf 'synthetic startup byte: \000\n'
awk 'BEGIN { for (i = 0; i < 30000; ++i) print "fixture startup chatter" }'
printf '%s\n' "Eager activation of shell 'default' failed (attempt 1); trying again."
printf '%s\n' "Kernel.EntityFramework.StoreFormatException: Incompatible kernel store definitions revision."
printf '%s\n' "Eager activation of shell 'default' failed (attempt 2); trying again."
''', encoding="utf-8")
            binary.chmod(0o700)
            with patch.dict(os.environ, {"PATH": f"{work}{os.pathsep}{os.environ['PATH']}"}):
                result = evidence.capture_activation_failure("container")
        self.assertEqual(result, {
            "attempt": 1, "category": "activation-failed", "reason": "sqlite-definitions-revision-mismatch",
            "exceptionTypes": ["StoreFormatException"],
        })

    def test_unavailable_stop_confirmation_does_not_replace_teardown(self):
        failure = subprocess.CalledProcessError(1, ["docker", "inspect"])
        with patch.object(evidence, "docker", side_effect=["false", "0", failure]), \
             patch.object(evidence.native, "cleanup") as cleanup, \
             patch.object(evidence, "capture_stopped_markers") as markers:
            evidence.stop_and_remove("container", markers)
        cleanup.assert_called_once_with("rm", "-f", "-v", "container")
        markers.assert_not_called()

    def test_reads_wal_marker_without_touching_original_or_returning_malformed_rows(self):
        with tempfile.TemporaryDirectory() as work:
            directory = Path(work)
            path = directory / "elsa-kernel.db"
            connection = sqlite3.connect(path)
            try:
                connection.execute("PRAGMA journal_mode=WAL")
                connection.execute("PRAGMA wal_autocheckpoint=0")
                connection.execute("CREATE TABLE KernelStoreVersions (Id, StoreSchema, MessageProtocol, JournalCodec)")
                connection.execute("INSERT INTO KernelStoreVersions VALUES (1, 3, 39, 1), (2, 2, 40, 0)")
                connection.commit()
                original = {file.name: file.read_bytes() for file in directory.iterdir()}
                self.assertEqual(evidence.capture_stopped_markers(directory), {
                    "status": "read", "format": (3, 39, 1), "definitions": (2, 40, 0),
                })
                self.assertEqual({file.name: file.read_bytes() for file in directory.iterdir()}, original)
                connection.execute("UPDATE KernelStoreVersions SET MessageProtocol = 'unexpected value' WHERE Id = 1")
                connection.commit()
                self.assertEqual(evidence.capture_stopped_markers(directory), {"status": "invalid-marker"})
            finally:
                connection.close()

    def test_requires_exact_definitions_marker_for_each_shipped_format(self):
        for expected_format, expected_definitions, wrong_definitions in (
            (store.PRIOR, store.PRIOR_DEFINITIONS, store.CURRENT_DEFINITIONS),
            (store.CURRENT, store.CURRENT_DEFINITIONS, store.PRIOR_DEFINITIONS),
        ):
            with self.subTest(format=expected_format), tempfile.TemporaryDirectory() as work:
                directory = Path(work)
                path = directory / store.KERNEL_DB
                with closing(sqlite3.connect(path)) as connection, connection:
                    connection.execute("CREATE TABLE KernelStoreVersions (Id, StoreSchema, MessageProtocol, JournalCodec)")
                    connection.execute("CREATE TABLE Nodes (LeaseUntil)")
                    connection.execute("INSERT INTO KernelStoreVersions VALUES (1, ?, ?, ?)", expected_format)
                    connection.execute("INSERT INTO KernelStoreVersions VALUES (2, ?, ?, ?)", wrong_definitions)

                with self.assertRaisesRegex(RuntimeError, "^Expected Actor definitions"):
                    store.wait_for_no_owners(directory, expected_format, expected_definitions)

                with closing(sqlite3.connect(path)) as connection, connection:
                    connection.execute("UPDATE KernelStoreVersions SET StoreSchema = ?, MessageProtocol = ?, "
                                       "JournalCodec = ? WHERE Id = 2", expected_definitions)

                receipt = store.wait_for_no_owners(directory, expected_format, expected_definitions)
                self.assertEqual(receipt["format"], expected_format)
                self.assertEqual(receipt["definitions"], expected_definitions)
                self.assertEqual(receipt["liveOwnerLeases"], 0)

    def test_captures_markers_between_verified_stop_and_removal_and_keeps_readiness_failure(self):
        actions = []
        running = True

        def docker(*args):
            nonlocal running
            actions.append(args[0])
            if args[0] == "stop":
                running = False
            if args[:3] == ("inspect", "--format", "{{.State.Running}}"):
                return "true" if running else "false"
            return "0" if args[0] == "inspect" else "container"

        def record_markers(data):
            self.assertFalse(running)
            actions.append("markers")
            return {"status": "read", "format": (3, 38, 1)}

        diagnostics = {}
        with tempfile.TemporaryDirectory() as work, \
             patch.object(evidence, "docker", side_effect=docker), \
             patch.object(evidence, "wait_ready", side_effect=RuntimeError("fixture readiness failure")), \
             patch.object(evidence, "capture_activation_failure", return_value={"category": "activation-failed"}), \
             patch.object(evidence, "capture_stopped_markers", side_effect=record_markers), \
             patch.object(evidence.native, "cleanup", side_effect=lambda *args: actions.append(args[0])):
            with self.assertRaisesRegex(RuntimeError, "fixture readiness failure"):
                directory = Path(work)
                with evidence.start_store_server("image", "network", directory, directory / "copy", "fixture-seed",
                                                 upgrade=True, startup_diagnostics=diagnostics):
                    self.fail("failed readiness reached the qualification body")

        self.assertEqual(diagnostics["stoppedStore"], {"status": "read", "format": (3, 38, 1)})
        self.assertLess(actions.index("stop"), actions.index("markers"))
        self.assertLess(actions.index("markers"), actions.index("rm"))


class StoreFixtureAuthoringTests(unittest.TestCase):
    def test_pinned_predecessor_submits_wait_and_publisher_with_legacy_keys(self):
        sequence = "Elsa.Activities.Sequence.Activities.Sequence"
        write_line = "Elsa.Activities.Primitives.Activities.WriteLine"
        event = "Elsa.Activities.Primitives.Activities.Event"
        publish_event = "Elsa.Activities.Primitives.Activities.PublishEvent"
        catalog = {key: {"headVersionId": key} for key in (sequence, write_line, event, publish_event)}
        submitted = []

        def match_activities(container, key):
            return [catalog[key]] if key in catalog else []

        def request(container, path, body):
            if path == "/design/workflows/definitions/submit":
                submitted.append(body["state"]["rootActivity"])
                return {"definition": {"id": "definition"}, "version": {"id": "version"}}
            if path == "/publishing/workflows/version/publish":
                return {"artifactId": "artifact", "sourceReferenceId": "source"}
            self.assertEqual(path, "/runtime/workflows/executables/artifact/execute")
            return {"workflowExecutionId": "execution"}

        @contextmanager
        def start_predecessor(role, data):
            self.assertEqual(role, "predecessor")
            yield "predecessor"

        with tempfile.TemporaryDirectory() as work, \
             patch.object(smoke, "matching_activities", side_effect=match_activities), \
             patch.object(smoke, "read_json", side_effect=request), \
             patch.object(store, "read_json", side_effect=request), \
             patch.object(store, "poll_run", side_effect=RuntimeError("authoring complete")):
            with self.assertRaisesRegex(RuntimeError, "^authoring complete$"):
                store.prove_store_upgrade(start_predecessor, {}, work=work)

        self.assertEqual([root["activityVersionId"] for root in submitted], [sequence, sequence])
        activities = [root["structure"]["payload"]["activities"] for root in submitted]
        self.assertEqual([[node["activityVersionId"] for node in workflow] for workflow in activities],
                         [[write_line, event, write_line], [publish_event]])
        self.assertEqual([[node["nodeId"] for node in workflow] for workflow in activities],
                         [["before", "event-wait", "after"], ["publish-event"]])

    def test_stock_sequence_and_write_line_use_only_modern_keys(self):
        catalog = {key: [{"headVersionId": key}] for key in ("Elsa.Sequence", "Elsa.WriteLine")}
        draft = {"definition": {"id": "definition"}, "version": {"id": "version"}}
        with patch.object(smoke, "matching_activities", side_effect=lambda container, key: catalog.get(key, [])), \
             patch.object(smoke, "read_json", return_value=draft) as request:
            line = smoke.profile_activity("current", smoke.WRITE_LINE, "write-line", {"text": "marker"})
            smoke.submit_lean_sequence("current", "stock fixture", [line])

        root = request.call_args.args[2]["state"]["rootActivity"]
        self.assertEqual(root["activityVersionId"], "Elsa.Sequence")
        self.assertEqual(root["structure"]["payload"]["activities"][0]["activityVersionId"], "Elsa.WriteLine")
