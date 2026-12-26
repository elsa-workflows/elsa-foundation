import json
from pathlib import Path
import re
import unittest
from unittest.mock import patch

import alert_red_main as alert

ROOT = Path(__file__).resolve().parents[2]
RUN = {'GITHUB_SERVER_URL': 'https://github.com', 'GITHUB_REPOSITORY': 'o/r', 'GITHUB_RUN_ID': '9',
       'GITHUB_ACTOR': 'someone', 'GITHUB_SHA': 'a' * 40}


class AlertRedMainTests(unittest.TestCase):
    def filed(self, event, open_issues, **results):
        needs = {job.replace('_', '-'): {'result': result} for job, result in results.items()}
        calls = []

        def gh(*arguments):
            calls.append(arguments)
            return json.dumps(open_issues) if arguments[1] == 'list' else ''

        with patch.dict(alert.os.environ, {**RUN, 'GITHUB_EVENT_NAME': event, 'NEEDS': json.dumps(needs)}), \
                patch.object(alert, 'gh', gh):
            alert.main()
        return [call for call in calls if call[1] != 'list']

    def test_each_failed_job_gets_its_own_issue_and_a_known_one_gets_a_comment(self):
        gate, suite = self.filed('schedule', [{'number': 7, 'title': 'main is red: CI nightly, Backend source'}],
                                 build_and_test='failure', core_only='success', shuffled='skipped', backend_source='failure')
        self.assertEqual(('issue', 'create', '--title', 'main is red: CI'), gate[:4])
        self.assertEqual(('issue', 'comment', '7'), suite[:3])

    def test_stale_generated_maps_file_nothing(self):
        self.assertEqual([], self.filed('push', [], build_and_test='success', generated_maps='failure'))

    def test_only_a_push_names_a_person(self):
        self.assertIn('push by @someone', self.filed('push', [], build_and_test='failure')[0][5])
        self.assertNotIn('@someone', self.filed('schedule', [], build_and_test='failure')[0][5])

    def test_every_nightly_job_reaches_an_alert(self):
        """A job that runs on the schedule is needed by its workflow's alert, directly or through another job."""
        for name in ('ci', 'nightly', 'engine'):
            jobs = dict(re.findall(r'^  ([a-z][\w-]*):\n((?:(?:    .*)?\n)*)', (ROOT / f'.github/workflows/{name}.yml')
                                   .read_text().split('\njobs:\n', 1)[1], re.M))
            needs = {job: re.findall(r'[\w-]+', (re.search(r'^    needs: (.*)$', body, re.M) or ['', ''])[1])
                     for job, body in jobs.items()}
            reached, pending = set(), ['alert']
            while pending:
                job = pending.pop()
                if job not in reached:
                    reached.add(job)
                    pending += needs[job]
            for job, body in jobs.items():
                condition = (re.search(r'^    if: (.*)$', body, re.M) or ['', ''])[1]
                if job not in reached and (not condition or "'schedule'" in condition):
                    self.fail(f'{name}.yml: no alert when `{job}` fails')


if __name__ == '__main__':
    unittest.main()
