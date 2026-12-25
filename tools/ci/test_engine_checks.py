import unittest

import engine_checks

PROGRAM = '''
if (args is ["cost", "sqlite"])
if (args is ["pg-park", var fence and ("checked" or "in-batch")])
if (args is [var cluster and ("pg-cluster" or "pg-cluster-member"), .. var options])
'''


class EngineChecksTests(unittest.TestCase):
    def problems(self, runs=(), not_run=(), elsewhere=''):
        checks = {'runs': list(runs), 'notRun': dict.fromkeys(not_run, 'reason')}
        return engine_checks.problems(engine_checks.commands_of(PROGRAM), checks, elsewhere)

    def test_only_the_first_argument_is_a_command(self):
        self.assertEqual({'cost', 'pg-park', 'pg-cluster', 'pg-cluster-member'}, engine_checks.commands_of(PROGRAM))

    def test_every_command_has_a_place(self):
        self.assertEqual([], self.problems([['cost sqlite', 'pg-park checked']], ['pg-cluster-member'], 'run.dll pg-cluster 4'))

    def test_a_command_that_nothing_runs_is_named(self):
        # `pg-cluster-member` in a workflow does not cover `pg-cluster`.
        found = self.problems(['cost sqlite', 'pg-park checked'], elsewhere='run.dll pg-cluster-member')
        self.assertEqual(1, len(found))
        self.assertIn('pg-cluster: nothing runs it', found[0])

    def test_a_stale_entry_is_named(self):
        found = self.problems(['cost sqlite', 'gone'], ['pg-park', 'pg-cluster', 'pg-cluster-member'])
        self.assertEqual(['gone: Program.cs has no such command.'], found)

    def test_a_later_process_gets_what_an_earlier_one_printed(self):
        self.assertEqual('restart a b in /tmp/x', engine_checks.fill_in(
            'restart {references} in {directory}', 'ok first\nreferences a b\nok last\n', '/tmp/x'))


if __name__ == '__main__':
    unittest.main()
