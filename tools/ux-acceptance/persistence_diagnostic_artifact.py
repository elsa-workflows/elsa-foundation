"""Project the temporary #6814 diagnostic for its single focused workflow run."""

import argparse
import json
import os
from pathlib import Path
import re

from focused import read_json, selection
from run import PERSISTENCE_DIAGNOSTIC_JOURNEYS, PROJECTS, persistence_diagnostic_receipt


def scope(source, titles, workflow_source):
    journeys = selection(source, titles)
    if source != workflow_source or set(journeys) != PERSISTENCE_DIAGNOSTIC_JOURNEYS:
        raise ValueError('The temporary diagnostic requires the exact workflow revision and the two approved journeys.')
    return sorted(journeys)


def projected_cases(index, journeys):
    cases = []
    for case in index.get('cases', []):
        if case.get('project') not in PROJECTS or case.get('journey') not in journeys:
            continue
        attempts = []
        for attempt in case.get('attempts', []):
            status, retry = attempt.get('status'), attempt.get('retry')
            if status in ('passed', 'failed', 'timedOut', 'skipped', 'interrupted') and type(retry) is int and retry >= 0:
                attempts.append({'status': status, 'retry': retry})
        status = case.get('status')
        cases.append({'project': case['project'], 'journey': case['journey'],
                      'status': status if status in ('expected', 'unexpected', 'flaky', 'skipped') else None,
                      'attempts': attempts})
    return cases


def project(output, review, upload, source, journeys, outcome, index_outcome):
    if outcome not in ('success', 'failure') or index_outcome not in ('success', 'failure'):
        raise ValueError('The execution and private index outcomes are required.')
    raw_report = read_json(output / 'report.json')
    raw_index = read_json(review / 'index.json')
    stages = ('build', 'isolated-field-gallery', 'restricted-identity', 'host-start', 'journeys', 'complete')
    report = {key: value for key in ('sourceSha', 'headSha', 'studioSourceSha')
              if isinstance(value := raw_report.get(key), str) and re.fullmatch(r'[a-f0-9]{40}', value)}
    report.update({key: raw_report[key] for key in ('dirty', 'studioDirty', 'ownedRootRemoved')
                   if type(raw_report.get(key)) is bool})
    executed = raw_report.get('executed')
    if type(executed) is int and 0 <= executed <= len(PROJECTS) * len(journeys):
        report['executed'] = executed
    report.update(
        journeys=journeys,
        status=raw_report.get('status') if raw_report.get('status') in ('passed', 'failed') else None,
        stage=raw_report.get('stage') if raw_report.get('stage') in stages else None,
        persistenceDiagnostic=persistence_diagnostic_receipt(output / 'backend.log'),
    )
    index = {'workflowSourceSha': source, 'requestedSourceSha': source,
             'testedSourceSha': report.get('sourceSha'), 'journeys': journeys, 'executionOutcome': outcome,
             'indexOutcome': index_outcome, 'reportStatus': report['status'],
             'runnerErrors': raw_index.get('runnerErrors') is not False,
             'cases': projected_cases(raw_index, journeys)}
    upload.mkdir()
    for name, value in (('report.json', report), ('index.json', index)):
        (upload / name).write_text(json.dumps(value, indent=2) + '\n', encoding='utf-8')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    commands.add_parser('validate')
    projection = commands.add_parser('project')
    for path in ('output', 'review', 'upload'):
        projection.add_argument(path, type=Path)
    args = parser.parse_args()
    source = os.environ['UX_PR_HEAD_SHA']
    journeys = scope(source, os.environ['UX_FOCUSED_JOURNEYS'], os.environ['GITHUB_SHA'])
    if args.command == 'validate':
        with open(os.environ['GITHUB_OUTPUT'], 'a', encoding='utf-8') as output:
            print(f'source_sha={source}', file=output)
        return
    project(args.output, args.review, args.upload, source, journeys,
            os.environ['UX_FOCUSED_OUTCOME'], os.environ['UX_FOCUSED_INDEX_OUTCOME'])


if __name__ == '__main__':
    main()
