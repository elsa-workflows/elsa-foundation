import copy
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import run
import shards


class ShardPlanTests(unittest.TestCase):
    def test_exact_inventory_is_deterministic_and_balanced(self):
        plan = shards.partition(run.NORMAL_JOURNEYS, run.JOURNEY_PROJECTS, shards.read_timings())
        reversed_plan = shards.partition(reversed(sorted(run.NORMAL_JOURNEYS)), run.JOURNEY_PROJECTS,
                                         shards.read_timings())
        self.assertEqual(plan, reversed_plan)
        expected = {(project, journey) for journey in run.NORMAL_JOURNEYS
                    for project in run.JOURNEY_PROJECTS[journey]}
        observed = [(project, journey) for group in plan for project, journey in group.cases]
        self.assertCountEqual(expected, observed)
        self.assertEqual(1, sum(group.gallery for group in plan))
        self.assertTrue(all(group.estimated_seconds < shards.DEADLINE_SECONDS for group in plan))
        self.assertTrue(all(group.journeys for group in plan))

    def test_new_journey_gets_explicit_fallback(self):
        groups = shards.partition(["new"], {"new": {"one", "two"}}, {}, count=1)
        self.assertEqual(2 * shards.UNKNOWN_CASE_SECONDS + shards.SETUP_SECONDS, groups[0].estimated_seconds)

    def test_missing_project_uses_same_journey_with_headroom(self):
        readings = {"journey": {"maxTraceSeconds": 32, "observedProjects": ["observed"]}}
        groups = shards.partition(["journey"], {"journey": {"observed", "unobserved"}}, readings, count=1)
        self.assertEqual(40 + shards.UNOBSERVED_PROJECT_SECONDS + shards.SETUP_SECONDS, groups[0].estimated_seconds)


class AggregateTests(unittest.TestCase):
    def setUp(self):
        self.plan = shards.partition(["ordinary", "supplement"], {"ordinary": {"a", "b"}, "supplement": {"c"}},
                                     {}, count=2)
        self.revision = "a" * 40
        self.attempt = "2"
        self.results = [self.result(group) for group in self.plan]
        self.names = shards.expected_artifacts(self.plan, self.revision, self.attempt)

    def result(self, group):
        return {
            "shard": group.name, "attempt": self.attempt, "source": self.revision, "producer": "success",
            "report": {"status": "passed", "stage": "complete", "sourceSha": self.revision,
                       "headSha": self.revision, "studioSourceSha": self.revision, "dirty": False,
                       "studioDirty": False, "composition": "normal", "ownedRootRemoved": True,
                       "shard": group.name, "journeys": list(group.journeys), "executed": len(group.cases),
                       "isolatedFieldGallery": {"sourceSha": self.revision, "executed": 1} if group.gallery else None},
            "runnerErrors": False,
            "cases": [{"project": project, "title": title, "status": "expected", "expectedStatus": "passed",
                       "results": [{"status": "passed", "retry": 0, "duration": 12,
                                    "missingArtifacts": []}]}
                      for project, title in group.cases],
        }

    def validate(self, results=None, names=None, matrix="success", external="success"):
        return shards.aggregate(self.plan, self.results if results is None else results, self.revision, self.attempt,
                                self.names if names is None else names, matrix, external)

    def test_requires_full_case_proof_and_rejects_bad_observations(self):
        self.assertFalse(self.validate())
        controls = {
            "duplicate shard": lambda rows: rows.append(copy.deepcopy(rows[0])),
            "missing shard": lambda rows: rows.pop(),
            "missing case": lambda rows: rows[0]["cases"].pop(),
            "duplicate case": lambda rows: rows[0]["cases"].append(copy.deepcopy(rows[0]["cases"][0])),
            "wrong case": lambda rows: rows[0]["cases"][0].update(title="unexpected"),
            "wrong source": lambda rows: rows[0]["report"].update(sourceSha="b" * 40),
            "wrong Studio source": lambda rows: rows[0]["report"].update(studioSourceSha="b" * 40),
            "wrong attempt": lambda rows: rows[0].update(attempt="1"),
            "skipped": lambda rows: rows[0]["cases"][0]["results"][0].update(status="skipped"),
            "failed": lambda rows: rows[0]["cases"][0]["results"][0].update(status="failed"),
            "timed out": lambda rows: rows[0]["cases"][0]["results"][0].update(status="timedOut"),
            "retried": lambda rows: rows[0]["cases"][0]["results"][0].update(retry=1),
            "missing trace": lambda rows: rows[0]["cases"][0]["results"][0].update(missingArtifacts=["trace"]),
            "runner error": lambda rows: rows[0].update(runnerErrors=True),
            "producer timeout": lambda rows: rows[0].update(producer="cancelled"),
            "missing gallery": lambda rows: rows[0]["report"].update(isolatedFieldGallery=None),
        }
        for label, mutate in controls.items():
            with self.subTest(label=label):
                rows = copy.deepcopy(self.results)
                mutate(rows)
                self.assertTrue(self.validate(results=rows))

    def test_missing_evidence_and_dependency_failure_fail_gate(self):
        self.assertTrue(self.validate(names=self.names - {next(iter(self.names))}))
        self.assertTrue(self.validate(matrix="failure"))
        self.assertTrue(self.validate(external="skipped"))
        self.assertTrue(self.validate(results=self.results + [self.results[0]]))

    def test_collect_preserves_raw_attempts_and_reports_missing_attachment(self):
        title = 'activity availability load failures and recovery'
        relative = 'studio/tests/acceptance/supplements.spec.ts'
        location = {'file': str(run.ROOT / relative), 'line': 17, 'column': 2}
        with tempfile.TemporaryDirectory() as output:
            root = Path(output)
            trace = root / 'trace.zip'
            trace.write_bytes(b'proof')
            raw = {'errors': [], 'suites': [{'suites': [{'specs': [{'title': title, 'tests': [{
                'projectName': 'availability-390-light', 'status': 'flaky', 'expectedStatus': 'passed',
                'results': [{'status': 'timedOut', 'retry': 0, 'duration': 120000, 'attachments': [],
                             'errors': [{'message': 'timer expired'},
                                        {'location': location, 'message': 'assertion detail'},
                                        {'location': dict(location, line=23)}],
                             'stdout': [{'text': 'private output'}]},
                            {'status': 'passed', 'retry': 1, 'duration': 123,
                             'errorLocation': location,
                             'attachments': [{'name': 'trace', 'path': str(trace)}]}],
            }]}]}]}]}
            (root / 'playwright.json').write_text(json.dumps(raw))
            receipt = shards.collect(root, '1', self.revision, self.attempt, 'failure')
            attempts = receipt['cases'][0]['results']
            self.assertEqual(['timedOut', 'passed'], [attempt['status'] for attempt in attempts])
            self.assertEqual([0, 1], [attempt['retry'] for attempt in attempts])
            self.assertIn('trace', attempts[0]['missingArtifacts'])
            self.assertNotIn('trace', attempts[1]['missingArtifacts'])
            self.assertIn('client-500-receipt.json', attempts[1]['missingArtifacts'])
            self.assertEqual({'file': relative, 'line': 17}, attempts[0]['failureLocation'])
            self.assertEqual({'status', 'retry', 'duration', 'missingArtifacts', 'failureLocation'}, set(attempts[0]))
            self.assertNotIn('failureLocation', attempts[1])

    def test_failed_attempt_uses_reporter_location_when_no_error_location_is_usable(self):
        relative = 'studio/tests/acceptance/journeys.spec.ts'
        location = {'file': str(run.ROOT / relative), 'line': 29}
        result = {'status': 'failed', 'errors': [None, {'location': dict(location, line=True)}],
                  'errorLocation': location}
        self.assertEqual({'file': relative, 'line': 29}, shards.failure_location(result))
        self.assertIsNone(shards.failure_location(dict(result, status='skipped')))

    def test_failure_location_omits_missing_or_untrusted_coordinates(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            acceptance = root / 'studio/tests/acceptance'
            acceptance.mkdir(parents=True)
            existing = acceptance / 'journeys.spec.ts'
            existing.touch()
            outside = root / 'outside.ts'
            outside.touch()
            with patch.object(run, 'ROOT', root):
                locations = [
                    {'file': str(outside), 'line': 4},
                    {'file': 'https://test.invalid/journeys.spec.ts', 'line': 4},
                    {'file': str(acceptance / '..' / 'acceptance' / existing.name), 'line': 4},
                    {'file': str(acceptance / 'missing.ts'), 'line': 4},
                    {'file': str(existing), 'line': True},
                    {'file': str(existing), 'line': '4'},
                    {'file': str(existing), 'line': 0},
                    {'file': str(existing), 'line': 2**53},
                ]
                self.assertIsNone(shards.failure_location({'status': 'failed', 'errors': [
                    {'location': location} for location in locations
                ]}))
