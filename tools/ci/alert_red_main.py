#!/usr/bin/env python3
"""File or update one `main is red` issue per failed job, for the `alert` job of a workflow that runs on main.

NEEDS is that job's `needs` context as JSON. One open issue exists per title: a job that stays red comments on it."""
from __future__ import annotations

import json
import os
import subprocess

GATE_JOB = 'build-and-test'
# A stale solution filter is a request to open a refresh PR, not a red main (see generated-maps in ci.yml).
FILES_NOTHING = 'generated-maps'


def failed_suites(needs: dict[str, dict]) -> list[str]:
    """`CI` for the required gate, `CI nightly, <job>` for every other failed job."""
    failed = [job for job, need in needs.items() if need['result'] == 'failure' and job != FILES_NOTHING]
    return ['CI' if job == GATE_JOB else f"CI nightly, {job.replace('-', ' ').capitalize()}" for job in failed]


def gh(*arguments: str) -> str:
    return subprocess.run(['gh', *arguments], check=True, stdout=subprocess.PIPE, text=True).stdout


def main() -> None:
    suites = failed_suites(json.loads(os.environ['NEEDS']))
    if not suites:
        print('::notice::Only Generated maps failed: stale solution filters are a refresh request. No issue filed.')
        return
    environment = os.environ
    run = f"{environment['GITHUB_SERVER_URL']}/{environment['GITHUB_REPOSITORY']}/actions/runs/{environment['GITHUB_RUN_ID']}"
    # A scheduled run's actor is whoever last edited the workflow, not anyone who caused the failure.
    trigger = f"push by @{environment['GITHUB_ACTOR']}" if environment['GITHUB_EVENT_NAME'] == 'push' else 'scheduled run'
    # Not `--search`: its index lags a new issue by up to a minute, and two quick merges would file it twice.
    open_issues = {issue['title']: issue['number']
                   for issue in json.loads(gh('issue', 'list', '--state', 'open', '--limit', '5000', '--json', 'number,title'))}
    for suite in suites:
        title = f'main is red: {suite}'
        body = f"""The **{suite}** checks failed against `main`.

- Commit: `{environment['GITHUB_SHA']}`
- Trigger: {trigger}
- Run: {run}

This run blocks nothing: the commit has already landed. Fix forward or revert.

Close this issue once the checks are green again and the cause is understood. A later green run does not close it, and
checks that stay red comment here instead of filing a second issue."""
        if title in open_issues:
            print(gh('issue', 'comment', str(open_issues[title]), '--body', body))
        else:
            print(gh('issue', 'create', '--title', title, '--body', body, '--label', 'needs-triage'))


if __name__ == '__main__':
    main()
