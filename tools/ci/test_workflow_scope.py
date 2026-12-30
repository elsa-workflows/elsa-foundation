"""Behavioral routing coverage for the consolidated validation entry point."""
import json
from pathlib import Path
import unittest
from unittest.mock import patch

import workflow_scope as scope


class WorkflowScopeTests(unittest.TestCase):
    patterns = json.loads(scope.PATHS.read_text())

    def selected(self, event='pull_request', paths=None):
        return scope.select(event, paths, self.patterns)

    def test_documentation_matches_no_filter(self):
        self.assertFalse(any(self.selected(paths=['docs/glossary/root.md']).values()))

    def test_studio_inputs_select_the_frontend_checks_on_every_event(self):
        for path in ['studio/src/Feature.ts', 'modules/Example/studio/Client/src/module.ts',
                     'tools/ux-acceptance/run.py', 'hosts/src/Elsa.Workbench.Host/shells.json',
                     'modules/Agent/agents/Core/Manifest.cs', 'Directory.Build.targets']:
            for event in ('push', 'pull_request', 'merge_group'):
                with self.subTest(path=path, event=event):
                    self.assertTrue(self.selected(event, [path])['studio'])

    def test_engine_inputs_select_the_engine_gate(self):
        for path in ['engine/src/Elsa.Workflows.Engine/Actors/EventAdmission.cs', 'tools/ci/engine_checks.py',
                     'foundation/Actors/src/Actors/Durable/Worker.cs',
                     'foundation/Actors/src/Persistence/EntityFrameworkCore/Commits/EfStore.cs',
                     'foundation/Actors/src/Core/Turns.cs', 'foundation/Actors/tests/Counter/Counter.cs']:
            with self.subTest(path=path):
                self.assertTrue(self.selected(paths=[path])['engine'])
        self.assertFalse(self.selected(paths=['studio/src/Feature.ts'])['engine'])

    def test_central_api_inputs_follow_only_the_owning_projects_filters(self):
        projects = ['studio/src/essentials/Elsa.Studio.Core/Elsa.Studio.Core.csproj',
                    'foundation/Mediator/src/Elsa.Mediator/Elsa.Mediator.csproj',
                    'engine/src/Activities/Core/Elsa.Activities.Core.csproj',
                    'foundation/Actors/src/Core/Elsa.Actors.Core.csproj']
        for project in projects:
            baseline = f'eng/public-api/{Path(project).stem}/PublicAPI.Unshipped.txt'
            with self.subTest(project=project), patch.object(scope.subprocess, 'run') as run:
                run.side_effect = [scope.subprocess.CompletedProcess([], 0, baseline),
                                   scope.subprocess.CompletedProcess([], 0, '\0'.join(projects))]
                paths = scope.changed_paths('pull_request', {}, 'a' * 40)
                self.assertEqual([baseline, project], paths)
                self.assertEqual(self.selected(paths=[project]), self.selected(paths=paths))

    def test_package_evidence_sees_the_whole_change(self):
        changed = ['tools/versioning/package-evidence/generate.mjs', 'docs/README.md']
        self.assertTrue(self.selected('merge_group', changed)['package-evidence'])

    def test_a_star_stays_within_one_directory(self):
        self.assertFalse(scope.matches('modules/Example/other/studio/a.ts', 'modules/*/studio/**'))

    def test_an_unreadable_diff_matches_every_filter(self):
        self.assertTrue(all(self.selected().values()))
        with patch.object(scope.subprocess, 'run') as run:
            run.return_value.returncode = 128
            self.assertIsNone(scope.changed_paths('pull_request', {}, 'a' * 40))
        self.assertIsNone(scope.changed_paths('push', {'before': '0' * 40}, 'a' * 40))

    def test_nightly_and_manual_runs_use_no_filter(self):
        for event in ('schedule', 'workflow_dispatch'):
            self.assertFalse(any(self.selected(event).values()))

    def tested(self, *checks, event='push'):
        found = [{'app': {'slug': app}, 'conclusion': conclusion} for app, conclusion in checks]
        with patch.dict(scope.os.environ, self.PUSH_ENV):
            return scope.already_tested(event, 'h' * 40, lambda _: {'check_runs': found})

    def test_a_push_the_merge_queue_tested_is_not_tested_again(self):
        self.assertTrue(self.tested(('github-actions', 'failure'), ('github-actions', 'success')))

    def test_a_push_without_a_green_gate_is_tested(self):
        self.assertFalse(self.tested())
        self.assertFalse(self.tested(('github-actions', 'failure'), ('github-actions', None), ('another-app', 'success')))

    def test_a_push_whose_checks_cannot_be_read_is_tested(self):
        def broken(_):
            raise OSError('HTTP 503')
        with patch.dict(scope.os.environ, self.PUSH_ENV):
            self.assertFalse(scope.already_tested('push', 'h' * 40, broken))

    def test_only_a_push_can_be_already_tested(self):
        for event in ('pull_request', 'merge_group', 'schedule', 'workflow_dispatch'):
            self.assertFalse(self.tested(('github-actions', 'success'), event=event))

    def test_deletion_is_not_hidden_by_rename_detection(self):
        with patch.object(scope.subprocess, 'run') as run:
            run.return_value.returncode = 0
            run.return_value.stdout = 'studio/deleted.ts\0'
            self.assertEqual(['studio/deleted.ts'], scope.changed_paths('pull_request', {}, 'a' * 40))
            self.assertIn('--no-renames', run.call_args.args[0])
            self.assertIn('-z', run.call_args.args[0])

    def test_merge_group_diffs_its_base_to_its_head(self):
        event = {'merge_group': {'base_sha': 'b' * 40, 'head_sha': 'a' * 40}}
        with patch.object(scope.subprocess, 'run') as run:
            run.return_value.returncode = 0
            run.return_value.stdout = 'docs/x.md\0'
            self.assertEqual(['docs/x.md'], scope.changed_paths('merge_group', event, 'a' * 40))
            self.assertIn(f"{'b' * 40}...{'a' * 40}", run.call_args.args[0])
        self.assertIsNone(scope.changed_paths('merge_group', {}, 'a' * 40))

    PUSH_ENV = {'GITHUB_REPOSITORY': 'o/r', 'GITHUB_REF_NAME': 'main', 'GITHUB_RUN_ID': '9',
                'GITHUB_WORKFLOW_REF': 'o/r/.github/workflows/ci.yml@refs/heads/main'}

    def history(self, runs, plan=None, ancestors=None, head='h' * 40, pages=None):
        """Runs newest first, as the API lists them; plan maps a run id to its Plan job's conclusion."""
        calls = []

        def fetch(path):
            calls.append(path)
            if '/jobs?' in path:
                run_id = int(path.split('/runs/')[1].split('/')[0])
                return {'jobs': [{'name': 'Architecture guards', 'conclusion': 'success'},
                                 {'name': scope.PLAN_JOB, 'conclusion': (plan or {}).get(run_id, 'success')}]}
            if pages is not None:
                return {'workflow_runs': pages[int(path.rsplit('page=', 1)[1]) - 1]}
            return {'workflow_runs': runs}

        with patch.dict(scope.os.environ, self.PUSH_ENV):
            base = scope.last_validated_push(head, fetch, lambda commit, _: commit in (ancestors or {r['head_sha'] for r in runs}))
        return base, calls

    @staticmethod
    def ci_run(run_id, sha, conclusion):
        return {'id': run_id, 'head_sha': sha * 40, 'conclusion': conclusion}

    def test_push_diffs_from_the_last_run_that_validated_skipping_cancelled_runs(self):
        # #4686: its merge commit's run was replaced while pending, so the next push's `before` hid its Studio change.
        base, calls = self.history([self.ci_run(8, 'c', 'cancelled'), self.ci_run(7, 'b', 'cancelled'),
                                    self.ci_run(6, 'a', 'success')])
        self.assertEqual('a' * 40, base)
        self.assertIn('/repos/o/r/actions/workflows/ci.yml/runs?event=push&branch=main&status=completed', calls[0])
        self.assertEqual(['/repos/o/r/actions/runs/6/jobs?filter=latest&per_page=100'], [c for c in calls if '/jobs?' in c])
        with patch.object(scope.subprocess, 'run') as run:
            run.return_value.returncode = 0
            run.return_value.stdout = 'studio/src/Feature.ts\0docs/x.md\0'
            changed = scope.changed_paths('push', {'before': 'c' * 40}, 'h' * 40, base)
            self.assertIn(f"{'a' * 40}..{'h' * 40}", run.call_args.args[0])
        self.assertTrue(self.selected('push', changed)['studio'])

    def test_a_failed_run_counts_as_validated(self):
        self.assertEqual('a' * 40, self.history([self.ci_run(8, 'a', 'failure'), self.ci_run(7, 'b', 'success')])[0])

    def test_runs_that_validated_nothing_are_skipped(self):
        runs = [self.ci_run(9, 'z', 'success'),           # this run itself (a re-run attempt)
                self.ci_run(8, 'y', 'success'),           # not an ancestor of this head
                self.ci_run(7, 'x', 'skipped'),
                self.ci_run(6, 'w', 'failure'),           # Plan itself failed: nothing was selected
                self.ci_run(5, 'v', 'timed_out'),
                self.ci_run(4, 'u', 'success')]
        base, _ = self.history(runs, plan={6: 'failure'}, ancestors={'z' * 40, 'x' * 40, 'w' * 40, 'v' * 40, 'u' * 40})
        self.assertEqual('u' * 40, base)

    def test_the_search_reads_later_pages_and_stops_at_the_last(self):
        full = [self.ci_run(100 + i, 'c', 'cancelled') for i in range(100)]
        base, calls = self.history([], pages=[full, [self.ci_run(5, 'a', 'success')]], ancestors={'c' * 40, 'a' * 40})
        self.assertEqual('a' * 40, base)
        self.assertEqual(['page=1', 'page=2'], [c.rsplit('&', 1)[1] for c in calls if '/workflows/' in c])
        base, calls = self.history([], pages=[[self.ci_run(8, 'c', 'cancelled')]], ancestors={'c' * 40})
        self.assertIsNone(base)
        self.assertEqual(1, len([c for c in calls if '/workflows/' in c]))

    def test_unreadable_or_missing_history_matches_every_filter(self):
        def broken(_):
            raise OSError('HTTP 503')
        with patch.dict(scope.os.environ, self.PUSH_ENV):
            self.assertIsNone(scope.last_validated_push('h' * 40, broken, lambda *_: True))
        self.assertIsNone(self.history([self.ci_run(8, 'c', 'cancelled')])[0])
        self.assertIsNone(scope.changed_paths('push', {'before': 'c' * 40}, 'h' * 40, None))
        self.assertTrue(self.selected('push', None)['studio'])

    def test_the_event_before_is_never_the_push_base(self):
        with patch.object(scope.subprocess, 'run') as run:
            run.return_value.returncode = 0
            run.return_value.stdout = ''
            scope.changed_paths('push', {'before': 'b' * 40}, 'h' * 40, 'a' * 40)
            self.assertIn(f"{'a' * 40}..{'h' * 40}", run.call_args.args[0])

    def test_main_reads_the_history_for_a_push_only(self):
        import tempfile
        for event_name, calls in (('push', 1), ('pull_request', 0), ('merge_group', 0), ('schedule', 0)):
            with self.subTest(event=event_name), tempfile.TemporaryDirectory() as tmp:
                event_path, output_path = Path(tmp, 'event.json'), Path(tmp, 'output')
                event_path.write_text(json.dumps({'before': 'b' * 40}))
                env = {'GITHUB_EVENT_PATH': str(event_path), 'GITHUB_EVENT_NAME': event_name,
                       'GITHUB_SHA': 'h' * 40, 'GITHUB_OUTPUT': str(output_path)}
                with patch.dict(scope.os.environ, env), \
                        patch.object(scope, 'already_tested', return_value=False), \
                        patch.object(scope, 'last_validated_push', return_value=None) as history, \
                        patch.object(scope.subprocess, 'run') as run:
                    run.return_value.returncode = 0
                    run.return_value.stdout = ''
                    scope.main()
                self.assertEqual(calls, history.call_count)
                if event_name == 'push':
                    self.assertIn('studio=true', output_path.read_text())

    def test_a_tested_push_skips_the_filters_unless_an_earlier_push_never_validated(self):
        import tempfile
        parent = 'p' * 40
        for push_base, studio in ((parent, 'false'), ('a' * 40, 'true'), (None, 'true')):
            with self.subTest(push_base=push_base), tempfile.TemporaryDirectory() as tmp:
                event_path, output_path = Path(tmp, 'event.json'), Path(tmp, 'output')
                event_path.write_text('{}')
                env = {'GITHUB_EVENT_PATH': str(event_path), 'GITHUB_EVENT_NAME': 'push', 'GITHUB_SHA': 'h' * 40,
                       'GITHUB_OUTPUT': str(output_path)}
                with patch.dict(scope.os.environ, env), patch.object(scope, 'already_tested', return_value=True), \
                        patch.object(scope, 'first_parent', return_value=parent), \
                        patch.object(scope, 'last_validated_push', return_value=push_base), \
                        patch.object(scope, 'changed_paths', side_effect=lambda *args: ['studio/package.json'] if args[3] else None):
                    scope.main()
                output = output_path.read_text().split()
                self.assertIn('already-tested=true', output)
                self.assertIn(f'studio={studio}', output)


if __name__ == '__main__':
    unittest.main()
