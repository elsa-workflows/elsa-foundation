"""Plan whole-journey shards and reconcile their hosted case and artifact evidence."""
from __future__ import annotations

import argparse
from collections import Counter
from dataclasses import dataclass
import json
import math
import os
from pathlib import Path
import sys

import run

SHARD_COUNT = 6
SETUP_SECONDS = 600
DEADLINE_SECONDS = 80 * 60
UNKNOWN_CASE_SECONDS = 120
UNOBSERVED_PROJECT_SECONDS = 60
EXTERNAL_PROFILES = {"base", "empty", "configuration", "provider-reader", "denied", "external-owned",
                     "hybrid", "missing-api", "missing-sessions"}


@dataclass(frozen=True)
class Shard:
    name: str
    journeys: tuple[str, ...]
    cases: tuple[tuple[str, str], ...]
    estimated_seconds: int
    gallery: bool


def read_timings():
    data = json.loads(Path(__file__).with_name("nightly-timings.json").read_text())
    return data["journeys"]


def partition(journeys, projects, timings, count=SHARD_COUNT):
    """Longest-first placement; complete journeys keep their applicable browser projects together."""
    weights = {}
    for title in journeys:
        if title not in timings:
            weights[title] = len(projects[title]) * UNKNOWN_CASE_SECONDS
            continue
        timing = timings[title]
        # Five seconds of slack, rounded up to five-second buckets, with a floor for fast failures.
        seconds = max(30, math.ceil((timing["maxTraceSeconds"] + 5) / 5) * 5)
        missing = projects[title] - set(timing["observedProjects"])
        weights[title] = len(projects[title]) * seconds + len(missing) * max(0, UNOBSERVED_PROJECT_SECONDS - seconds)
    if not 1 <= count <= len(weights):
        raise ValueError(f"Cannot partition {len(weights)} journeys into {count} nonempty shards")
    groups = [[] for _ in range(count)]
    totals = [SETUP_SECONDS] * count
    for title in sorted(weights, key=lambda title: (-weights[title], title)):
        index = min(range(count), key=lambda index: (totals[index], index))
        groups[index].append(title)
        totals[index] += weights[title]
    return [
        Shard(str(index + 1), tuple(sorted(group)),
              tuple(sorted((project, title) for title in group for project in projects[title])),
              totals[index], index == 0)
        for index, group in enumerate(groups)
    ]


def current_plan():
    return partition(run.NORMAL_JOURNEYS, run.JOURNEY_PROJECTS, read_timings())


def artifact_name(kind, source, attempt, shard=None):
    base = f"{kind}-{source}-{attempt}"
    return base if shard is None else f"{base}-shard-{shard}"


def expected_artifacts(plan, source, attempt):
    names = {artifact_name(kind, source, attempt, shard.name)
             for shard in plan for kind in ("studio-ux", "studio-ux-result", "studio-ux-command")}
    return names | {artifact_name("external-auth-ux", source, attempt)}


def read_json(path):
    if path.is_file():
        return json.loads(path.read_text())
    return None


def failure_location(result):
    if result.get("status") not in ("failed", "timedOut"):
        return None

    # Playwright's first error can have no location, especially for a timeout.
    errors = result.get("errors")
    locations = []
    if isinstance(errors, list):
        locations.extend(error.get("location") for error in errors if isinstance(error, dict))
    locations.append(result.get("errorLocation"))
    acceptance = run.ROOT / "studio/tests/acceptance"
    for location in locations:
        if not isinstance(location, dict):
            continue
        file, line = location.get("file"), location.get("line")
        # Playwright line numbers are positive JavaScript integers.
        if not isinstance(file, str) or type(line) is not int or not 0 < line < 2**53:
            continue
        path = Path(file)
        if path.suffix != ".ts" or not path.is_relative_to(acceptance) or ".." in path.parts:
            continue
        relative = path.relative_to(run.ROOT).as_posix()
        if len(relative) > 256 or not relative.isprintable():
            continue
        try:
            if path.resolve(strict=True) == path and path.is_file():
                return {"file": relative, "line": line}
        except (OSError, RuntimeError):
            continue
    return None


def collect(directory, shard, source, attempt, producer):
    report = read_json(directory / "report.json")
    playwright = read_json(directory / "playwright.json")
    cases = []
    for project, title, test in run.case_rows(playwright or {}):
        attachments = run.required_artifacts(title) if title in run.JOURNEYS else set()
        attempts = []
        for result in test.get("results", []):
            existing = {item.get("name") for item in result.get("attachments", [])
                        if run.is_artifact_file(item, directory)}
            observation = {"status": result.get("status"), "retry": result.get("retry"),
                           "duration": result.get("duration"), "missingArtifacts": sorted(attachments - existing)}
            location = failure_location(result)
            if location is not None:
                observation["failureLocation"] = location
            attempts.append(observation)
        cases.append({"project": project, "title": title, "status": test.get("status"),
                      "expectedStatus": test.get("expectedStatus"), "results": attempts})
    keys = ("status", "stage", "sourceSha", "headSha", "studioSourceSha", "dirty", "studioDirty", "shard",
            "journeys", "executed", "composition", "ownedRootRemoved", "isolatedFieldGallery", "error", "cleanupError")
    return {"shard": shard, "attempt": attempt, "source": source, "producer": producer,
            "report": {key: report.get(key) for key in keys} if report else {},
            "runnerErrors": playwright is None or bool(playwright.get("errors")), "cases": cases}


def check_cases(shard, result):
    cases = result.get("cases", [])
    expected = Counter(shard.cases)
    actual = Counter((item.get("project"), item.get("title")) for item in cases)
    errors = [f"missing case {key!r}" for key in expected - actual]
    errors += [f"duplicate or unexpected case {key!r} ({actual[key]} observed)" for key in actual - expected]
    for item in cases:
        attempts = item.get("results", [])
        if (item.get("status") != "expected" or item.get("expectedStatus") != "passed" or len(attempts) != 1
                or attempts[0].get("status") != "passed" or attempts[0].get("retry") != 0
                or not isinstance(attempts[0].get("duration"), (int, float)) or attempts[0]["duration"] < 0
                or attempts[0].get("missingArtifacts") != []):
            errors.append(f"{item.get('project')} / {item.get('title')}: invalid execution {attempts!r}")
    return errors


def aggregate(plan, results, source, attempt, artifacts, matrix_result, external_result):
    errors = []
    if matrix_result != "success":
        errors.append(f"Composed matrix result: {matrix_result}")
    if external_result != "success":
        errors.append(f"External sign-in result: {external_result}")
    missing = expected_artifacts(plan, source, attempt) - set(artifacts)
    errors.extend(f"Missing retained artifact: {name}" for name in sorted(missing))
    counts = Counter(result.get("shard") for result in results)
    by_name = {result.get("shard"): result for result in results}
    for group in plan:
        if counts[group.name] != 1:
            errors.append(f"Shard {group.name}: expected one receipt, found {counts[group.name]}")
            continue
        result = by_name[group.name]
        report = result.get("report", {})
        if result.get("source") != source or result.get("attempt") != attempt:
            errors.append(f"Shard {group.name}: receipt has the wrong source or workflow attempt")
        if result.get("producer") != "success" or result.get("runnerErrors") is not False:
            errors.append(f"Shard {group.name}: producer {result.get('producer')}, runner/report error: {result.get('runnerErrors')}")
        if (any(report.get(key) != source for key in ("sourceSha", "headSha", "studioSourceSha"))
                or report.get("dirty") is not False or report.get("studioDirty") is not False
                or report.get("shard") != group.name or report.get("journeys") != list(group.journeys)
                or report.get("composition") != "normal"):
            errors.append(f"Shard {group.name}: source provenance or journey selection mismatch")
        if (report.get("status") != "passed" or report.get("stage") != "complete"
                or report.get("ownedRootRemoved") is not True or report.get("executed") != len(group.cases)):
            errors.append(f"Shard {group.name}: incomplete producer proof ({report.get('error') or report.get('stage')})")
        gallery = report.get("isolatedFieldGallery")
        if (group.gallery and (not gallery or gallery.get("sourceSha") != source or not gallery.get("executed"))
                or not group.gallery and gallery is not None):
            errors.append(f"Shard {group.name}: isolated gallery proof missing, duplicated, or from the wrong revision")
        errors.extend(f"Shard {group.name}: {error}" for error in check_cases(group, result))
    unexpected = counts.keys() - {group.name for group in plan}
    errors.extend(f"Unexpected shard receipt: {name!r}" for name in sorted(unexpected, key=repr))
    return errors


def verify_external(root, source):
    observed = []
    for path in sorted(root.glob("elsa-3579-full-studio-*/studio-receipt.json")):
        receipt = read_json(path)
        observed.append(receipt.get("profile", "base"))
        proof = read_json(path.parent / "build-provenance.json")
        browser = read_json(path.parent / "browser-receipt.json")
        if (receipt.get("passed") is not True or receipt.get("fullStudioHost") is not True
                or receipt.get("sourceSha") != source or receipt.get("headSha") != source
                or receipt.get("dirty") is not False or receipt.get("kind") != "composed-source"
                or not proof or proof.get("sourceSha") != source or not proof.get("servedModule")
                or not browser or browser.get("passed") is not True
                or not any(image.stat().st_size for image in path.parent.glob("*.png"))):
            raise ValueError(f"Incomplete or wrong-revision external sign-in evidence: {path.name} ({observed[-1]})")
    if Counter(observed) != Counter(EXTERNAL_PROFILES):
        raise ValueError(f"External sign-in profile inventory differs: {observed}")
    print(f"Verified {len(observed)} source-bound external sign-in profiles")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("plan")
    record = sub.add_parser("collect")
    record.add_argument("directory", type=Path)
    record.add_argument("shard")
    record.add_argument("producer")
    verify = sub.add_parser("aggregate")
    verify.add_argument("receipts", type=Path)
    verify.add_argument("artifacts", type=Path)
    verify.add_argument("matrix_result")
    verify.add_argument("external_result")
    external = sub.add_parser("verify-external")
    external.add_argument("directory", type=Path)
    args = parser.parse_args()
    plan = current_plan()
    if args.command == "plan":
        for group in plan:
            summary = f"Shard {group.name}: {len(group.cases)} cases, {group.estimated_seconds // 60}m estimated"
            if group.estimated_seconds >= DEADLINE_SECONDS:
                summary = f"::warning::{summary}; estimate reaches the owned deadline"
            print(summary, file=sys.stderr)
        print(json.dumps({"shard": [group.name for group in plan]}))
        return
    source = os.environ["GITHUB_SHA"]
    attempt = os.environ["GITHUB_RUN_ATTEMPT"]
    if args.command == "collect":
        print(json.dumps(collect(args.directory, args.shard, source, attempt, args.producer)))
    elif args.command == "verify-external":
        verify_external(args.directory, source)
    else:
        results = [read_json(path) for path in sorted(args.receipts.glob("*/result.json"))]
        artifacts = set(args.artifacts.read_text().splitlines()) if args.artifacts.is_file() else set()
        errors = aggregate(plan, results, source, attempt, artifacts, args.matrix_result, args.external_result)
        if errors:
            raise SystemExit("\n".join(errors))
        print(f"Verified {sum(len(group.cases) for group in plan)} composed cases across {len(plan)} independent shards, "
              f"one isolated gallery and {len(EXTERNAL_PROFILES)} external sign-in profiles at {source}")


if __name__ == "__main__":
    main()
