#!/usr/bin/env python3
"""Apply CI's path filters (workflow-paths.json) to the change, for ci.yml's Plan job.

Writes one output per filter, plus `already-tested`: whether the merge queue already ran `Build & test` on this commit."""
from __future__ import annotations

import json
import os
from pathlib import Path
import re
import subprocess
from typing import Callable
import urllib.request

ROOT = Path(__file__).resolve().parents[2]
PATHS = ROOT / 'tools/ci/workflow-paths.json'


def matches(path: str, pattern: str) -> bool:
    # GitHub path filters: * stays within a segment, ** crosses directories.
    expression = re.escape(pattern).replace(r'\*\*', '.*').replace(r'\*', '[^/]*').replace(r'\?', '[^/]')
    return re.fullmatch(expression, path) is not None


def select(event_name: str, changed: list[str] | None, patterns: dict[str, list[str]]) -> dict[str, bool]:
    """Which filters the change matches. None means the diff is unavailable: every filter of the event matches."""
    result = dict.fromkeys(patterns, False)
    if event_name not in {'push', 'pull_request', 'merge_group'}:
        return result
    for name, filters in patterns.items():
        result[name] = changed is None or any(matches(path, pattern) for path in changed for pattern in filters)
    return result


# A run of this workflow that ran to a verdict. A cancelled run (on main usually a pending run replaced
# by a newer push, see the concurrency block in ci.yml) or a skipped one (a [skip ci] head) validated nothing.
VALIDATED_CONCLUSIONS = frozenset({'success', 'failure'})
PLAN_JOB = 'Plan'
RUN_PAGES = 3


def github_json(path: str) -> dict:
    api = os.environ.get('GITHUB_API_URL', 'https://api.github.com')
    request = urllib.request.Request(f'{api}{path}', headers={
        'Accept': 'application/vnd.github+json', 'X-GitHub-Api-Version': '2022-11-28',
        'Authorization': f"Bearer {os.environ['GH_TOKEN']}"})
    with urllib.request.urlopen(request, timeout=30) as response:
        return json.load(response)


def already_tested(event_name: str, head: str, fetch: Callable[[str], dict] = github_json) -> bool:
    """Whether the merge queue already ran `Build & test` on the commit this push landed. Unreadable means no."""
    if event_name != 'push':
        return False
    repository = os.environ['GITHUB_REPOSITORY']
    try:
        checks = fetch(f'/repos/{repository}/commits/{head}/check-runs'
                       '?check_name=Build%20%26%20test&filter=all&per_page=100')['check_runs']
    except Exception as error:  # noqa: BLE001 - any failure to read the result runs the whole gate
        print(f'::warning::Cannot read the checks of {head} ({error}); running the whole gate.')
        return False
    return any(check['app']['slug'] == 'github-actions' and check['conclusion'] == 'success' for check in checks)


def is_ancestor(commit: str, head: str) -> bool:
    return subprocess.run(['git', 'merge-base', '--is-ancestor', commit, head], cwd=ROOT,
                          capture_output=True).returncode == 0


def first_parent(head: str) -> str:
    return subprocess.run(['git', 'rev-parse', f'{head}^1'], cwd=ROOT, capture_output=True, text=True).stdout.strip()


def last_validated_push(head: str, fetch: Callable[[str], dict] = github_json,
                        ancestor: Callable[[str, str], bool] = is_ancestor) -> str | None:
    """The head of the newest earlier push run of this workflow on this branch that validated its change (#4713).

    A push run diffed only from the event's `before` loses the change of every run in between that validated
    nothing: a pending run that a newer push replaced, or a push whose head carried [skip ci]. Diffing from the last
    validated head instead means every change on main reaches at least one run's path filters. A failed run counts:
    it ran its selected jobs and filed "main is red". None means no such run can be read: every filter matches."""
    repository, branch = os.environ['GITHUB_REPOSITORY'], os.environ['GITHUB_REF_NAME']
    run_id = int(os.environ.get('GITHUB_RUN_ID', '0'))
    workflow = os.environ.get('GITHUB_WORKFLOW_REF', '/ci.yml@').split('@', 1)[0].rsplit('/', 1)[-1]
    try:
        for page in range(1, RUN_PAGES + 1):
            runs = fetch(f'/repos/{repository}/actions/workflows/{workflow}/runs'
                         f'?event=push&branch={branch}&status=completed&per_page=100&page={page}')['workflow_runs']
            for run in runs:
                if (run['id'] == run_id or run.get('conclusion') not in VALIDATED_CONCLUSIONS
                        or not ancestor(run['head_sha'], head)):
                    continue
                jobs = fetch(f"/repos/{repository}/actions/runs/{run['id']}/jobs?filter=latest&per_page=100")['jobs']
                if any(job['name'] == PLAN_JOB and job.get('conclusion') == 'success' for job in jobs):
                    print(f"Change scope: from {run['head_sha']}, the head of run {run['id']} ({run['conclusion']}), "
                          'the last push run on this branch that validated its change.')
                    return run['head_sha']
            if len(runs) < 100:
                break
    except Exception as error:  # noqa: BLE001 - any failure to read the history widens the scope, never narrows it
        print(f'::warning::Cannot read the earlier runs ({error}); matching every path filter.')
        return None
    print('::warning::No earlier push run validated an ancestor of this commit; matching every path filter.')
    return None


def changed_paths(event_name: str, event: dict, head: str, push_base: str | None = None) -> list[str] | None:
    if event_name not in {'push', 'pull_request', 'merge_group'}:
        return []
    # PR merge commit first parent is the base branch today (main or initiative/*), rather than the stale base.sha. A
    # merge-queue entry names its own parent: base_sha is the commit the entry was built on, and head (GITHUB_SHA) is the
    # entry's merge result. A push diffs from the last validated head (last_validated_push), never the event's
    # `before`, which can belong to a run that was cancelled before it ran anything.
    if event_name == 'pull_request':
        base = f'{head}^1'
    elif event_name == 'merge_group':
        base = event.get('merge_group', {}).get('base_sha', '')
    else:
        base = push_base or ''
    if not base or set(base) == {'0'}:
        return None
    diff_range = f'{base}..{head}' if event_name == 'push' else f'{base}...{head}'
    diff = subprocess.run(['git', 'diff', '--name-only', '--no-renames', '-z', diff_range],
                          cwd=ROOT, capture_output=True, text=True)
    if diff.returncode:
        print('::warning::Cannot read the change scope; matching every path filter.')
        return None
    paths = [path for path in diff.stdout.split('\0') if path]
    # Route a baseline edit through its project's existing filters. A move or deletion
    # still includes the old project path in the diff, and unknown owners widen scope.
    names = {Path(path).parent.name for path in paths if path.startswith('eng/public-api/')}
    if names:
        tree = subprocess.run(['git', 'ls-tree', '-r', '--name-only', '-z', head],
                              cwd=ROOT, capture_output=True, text=True)
        owners = [path for path in tree.stdout.split('\0') if path.endswith('.csproj') and Path(path).stem in names]
        if tree.returncode or {Path(path).stem for path in owners} != names:
            return None
        paths.extend(owners)
    return paths


def main() -> None:
    event = json.loads(Path(os.environ['GITHUB_EVENT_PATH']).read_text())
    event_name = os.environ['GITHUB_EVENT_NAME']
    head = os.environ['GITHUB_SHA']
    patterns = json.loads(PATHS.read_text())
    tested = already_tested(event_name, head)
    push_base = last_validated_push(head) if event_name == 'push' else None
    if tested:
        print(f'Build & test already passed on {head} in the merge queue: not repeated.')
    # The queue ran the filtered checks for this commit's own change only. An earlier push that never validated, such as
    # a replaced pending one, still needs them.
    if tested and push_base == first_parent(head):
        selected = dict.fromkeys(patterns, False)
    else:
        selected = select(event_name, changed_paths(event_name, event, head, push_base), patterns)
    selected['already-tested'] = tested
    with open(os.environ['GITHUB_OUTPUT'], 'a') as output:
        for name, enabled in selected.items():
            output.write(f'{name}={str(enabled).lower()}\n')
    print(json.dumps(selected, sort_keys=True))


if __name__ == '__main__':
    main()
