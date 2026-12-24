#!/usr/bin/env python3
"""Turn the test tier manifest into CI shard matrices (spec 263).

tools/ci/test-tiers.json assigns every test project to the PR tier or the integration tier and records the shard
grouping. This script reads it and writes the GitHub Actions matrices the shard jobs run. It needs no .NET build, so
the plan job that calls it stays off the critical path. The generator's `test-tiers-check` validates the manifest
against the project graph; this script trusts that check and only refuses JSON it cannot use.

Usage:
  test_tiers.py select --tier pr|full|push|nightly [--manifest <file>] [--base <sha> --head <sha>]
                       [--event <github event>] [--github-output <file>] [--summary <file>]
  test_tiers.py check-docs [--root <dir>]
  test_tiers.py --self-test

CLI tiers:
  pr       PR shards. When `integrationLeavesPrTier` is false, these already include the integration tests.
  full     Integration and EF container shards only.
  push     PR shards plus separate integration shards when `integrationLeavesPrTier` is true.
  nightly  The `push` tier plus EF container shards.

With `--event pull_request`, tools/ci/affected_tests.py uses the diff to select affected test projects (#3787).
Empty shards drop out, though one PR shard may be needed to build the solution. Other events keep every shard
in the requested tier. On a push to main, CI requests `pr`.
"""

from __future__ import annotations

import argparse
import contextlib
import hashlib
import io
import json
import re
import os
import subprocess
import sys
import tempfile
from collections.abc import Callable

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import affected_tests  # noqa: E402

MANIFEST = "tools/ci/test-tiers.json"
RULESET = "main-2"
FULL_TIER_CONTEXT = "Full tier"


class ManifestError(Exception):
    pass


def load(text: str) -> dict:
    try:
        manifest = json.loads(text)
    except json.JSONDecodeError as error:
        raise ManifestError(f"{MANIFEST} is not valid JSON: {error}") from error
    if not isinstance(manifest, dict) or manifest.get("schema") != 1:
        raise ManifestError(f"{MANIFEST}: expected an object with \"schema\": 1")
    for key in ("projects", "splits", "shards", "containerSuites", "quarantine"):
        if key not in manifest:
            raise ManifestError(f"{MANIFEST}: missing \"{key}\"")
    return manifest


def class_filter(classes: list[str], negate: bool) -> str:
    # The trailing dot stops `FooTests` from also matching `FooTestsExtra`.
    if negate:
        return "&".join(f"FullyQualifiedName!~{name}." for name in classes)
    return "|".join(f"FullyQualifiedName~{name}." for name in classes)


def unit_run(manifest: dict, unit: str) -> dict:
    """A shard unit is a project path, or `<project>#<group>` for one class group of a split project."""
    project, _, group = unit.partition("#")
    if not group:
        if project in manifest["splits"]:
            raise ManifestError(f"{MANIFEST}: `{project}` is split; a shard must name one of its groups")
        return {"project": project, "group": "", "filter": ""}
    groups = manifest["splits"].get(project, {}).get("groups", [])
    chosen = next((g for g in groups if g.get("name") == group), None)
    if chosen is None:
        raise ManifestError(f"{MANIFEST}: unit `{unit}` names no group of a split project")
    if chosen.get("rest"):
        siblings = [name for g in groups if not g.get("rest") for name in g.get("classes", [])]
        return {"project": project, "group": group, "filter": class_filter(siblings, negate=True)}
    return {"project": project, "group": group, "filter": class_filter(chosen.get("classes", []), negate=False)}


Keep = Callable[[str], bool]


def _all(project: str) -> bool:
    return True


def test_matrix(manifest: dict, shards: list[dict], prefix: str, keep: Keep = _all) -> dict:
    include = []
    for shard in shards:
        runs = [run for run in (unit_run(manifest, unit) for unit in shard["units"]) if keep(run["project"])]
        if not runs:
            continue
        include.append({
            "shard": f"{prefix}{shard['name']}",
            "whole": sorted(run["project"] for run in runs if not run["filter"]),
            "split": [run for run in runs if run["filter"]],
        })
    return {"include": include}


def container_matrix(manifest: dict, keep: Keep = _all) -> dict:
    suites = {suite["suite"]: suite for suite in manifest["containerSuites"]}
    secrets = manifest.get("secretsCompositionSuite", {}).get("suite")
    secrets_project = manifest.get("secretsCompositionSuite", {}).get("project", "")
    include = []
    for shard in manifest["shards"].get("containers", []):
        unknown = [name for name in shard["suites"] if name not in suites and name != secrets]
        if unknown:
            raise ManifestError(f"{MANIFEST}: container shard `{shard['name']}` names unknown suites {unknown}")
        kept = [suites[name] for name in shard["suites"] if name in suites and keep(suites[name]["project"])]
        with_secrets = secrets in shard["suites"] and keep(secrets_project)
        if not kept and not with_secrets:
            continue
        include.append({
            "shard": shard["name"],
            "suites": kept,
            "secrets": with_secrets,
            "secretsProject": secrets_project,
        })
    return {"include": include}


def build_proof_shard(manifest: dict) -> list[dict]:
    """One PR shard cut to its quickest whole project. A lone PR shard builds the whole solution. When a pull request
    keeps no PR-tier test but changes a solution project that neither Architecture guards nor Core-only builds, this
    shard keeps the solution build, and the compile-break check it gives (#543), in `Build & test`."""
    medians = {entry["project"]: entry.get("medianMinutes") for entry in manifest["projects"]}
    best = None
    for shard in manifest["shards"]["pr"]:
        for unit in shard["units"]:
            if "#" in unit:
                continue
            minutes = medians.get(unit)
            cost = minutes if isinstance(minutes, (int, float)) else float("inf")
            if best is None or cost < best[0]:
                best = (cost, shard["name"], unit)
    return [{"name": best[1], "units": [best[2]]}] if best else manifest["shards"]["pr"][:1]


def select(manifest: dict, tier: str, keep: Keep = _all, build_proof: bool = False) -> dict[str, dict]:
    """`keep` says which test projects run: all of them unless a pull request narrows it. With `build_proof`, a PR
    tier that keeps no shard still gets one, cut to its quickest project, so the solution is still built."""
    switch = bool(manifest.get("integrationLeavesPrTier"))
    shards = manifest["shards"]
    empty = {"include": []}
    pr = test_matrix(manifest, shards["pr"], "", keep)
    if build_proof and not pr["include"]:
        pr = test_matrix(manifest, build_proof_shard(manifest), "")
    integration = test_matrix(manifest, shards["integration"], "", keep)
    containers = container_matrix(manifest, keep)
    if tier == "pr":
        return {"pr": pr, "integration": empty, "container": empty}
    if tier == "full":
        return {"pr": empty, "integration": integration, "container": containers}
    if tier in ("push", "nightly"):
        # While the switch is off, the PR shards already carry the integration units; running the integration shards
        # as well would run those tests twice.
        return {"pr": pr, "integration": integration if switch else empty,
                "container": containers if tier == "nightly" else empty}
    raise ManifestError(f"unknown tier `{tier}`")


def build_roots_digest(projects: list[str]) -> str:
    return hashlib.sha256(("\n".join(sorted(projects)) + "\n").encode()).hexdigest()


def mark_focused_builds(manifest: dict, entries: list[dict]) -> None:
    """Only use a root set previously qualified on an isolated runner. Keep one scheduled full compile."""
    qualified = {shard["name"]: shard.get("qualifiedBuildRootsSha256") for shard in manifest["shards"]["pr"]}
    focused = [entry for entry in entries if not entry["split"]
               and build_roots_digest(entry["whole"]) == qualified[entry["shard"]]]
    if len(focused) == len(entries):
        focused = focused[1:]  # The first scheduled entry supplies the full compile when all are eligible.
    for entry in focused:
        entry["buildSelectedProjects"] = True


def job_entry(manifest: dict, shard: str, projects: list[str]) -> dict:
    """A run_shard.py entry for a job outside the shard matrix (Architecture guards, Core-only), so it gets the same
    retry, quarantine and reporting (FR-004). Only manifest test projects are kept: a solution filter also lists
    source projects."""
    tests = {entry["project"] for entry in manifest["projects"]}
    return {"shard": shard, "whole": sorted(project for project in projects if project in tests), "split": []}


def slnf_projects(text: str) -> list[str]:
    return [project.replace("\\", "/") for project in json.loads(text)["solution"]["projects"]]


def switch_turned_on(base_text: str | None, head: dict) -> bool:
    if not head.get("integrationLeavesPrTier"):
        return False
    if base_text is None:
        return True
    try:
        return not json.loads(base_text).get("integrationLeavesPrTier")
    except json.JSONDecodeError:
        return True


def ruleset_requires(context: str, fetch: Callable[[str], object]) -> bool:
    for ruleset in fetch("rulesets") or []:
        if ruleset.get("name") != RULESET:
            continue
        detail = fetch(f"rulesets/{ruleset['id']}") or {}
        for rule in detail.get("rules", []):
            if rule.get("type") == "required_status_checks":
                checks = rule.get("parameters", {}).get("required_status_checks", [])
                if any(check.get("context") == context for check in checks):
                    return True
    return False


def gh_fetch(path: str) -> object:
    repo = os.environ.get("GITHUB_REPOSITORY", "elsa-workflows/elsa-foundation")
    result = subprocess.run([os.environ.get("GH", "gh"), "api", f"repos/{repo}/{path}"],
                            capture_output=True, text=True, check=True)
    return json.loads(result.stdout)


def git_show(sha: str, path: str) -> str | None:
    result = subprocess.run(["git", "show", f"{sha}:{path}"], capture_output=True, text=True)
    return result.stdout if result.returncode == 0 else None


def summary_table(matrices: dict[str, dict]) -> str:
    lines = ["### Test shards", "", "| Matrix | Shard | Projects | Class groups |", "|---|---|---|---|"]
    for name, matrix in matrices.items():
        for entry in matrix["include"]:
            if name == "container":
                lines.append(f"| {name} | {entry['shard']} | {len(entry['suites'])} suites"
                             f"{' + Secrets EF proof' if entry['secrets'] else ''} | |")
            else:
                groups = ", ".join(run["group"] for run in entry["split"])
                lines.append(f"| {name} | {entry['shard']} | {len(entry['whole'])} | {groups} |")
    if any(entry.get("wholeTestFilters") for entry in matrices["pr"]["include"]):
        lines.extend(["", "The ETL test project runs except for the worker methods listed in #6604."])
    return "\n".join(lines) + "\n"


def _selected_projects(matrices: dict[str, dict]) -> set[str]:
    projects = set()
    for name, matrix in matrices.items():
        for entry in matrix["include"]:
            if name == "container":
                projects.update(suite["project"] for suite in entry["suites"])
                if entry["secrets"]:
                    projects.add(entry["secretsProject"])
            else:
                projects.update(entry["whole"])
                projects.update(run["project"] for run in entry["split"])
    return projects


def affected_summary(decision: affected_tests.Decision | None, matrices: dict[str, dict], totals: dict[str, dict],
                     build_proof: bool, limit: int = 40) -> str:
    """Why this run's shards were chosen, for the step summary."""
    lines = ["### Affected tests", ""]
    if decision is None:
        lines.append("CI filters shards by changed files only on pull requests. "
                     "This run keeps every shard in the requested tier.")
    elif decision.everything:
        lines.append(f"Every shard: {decision.reason}.")
    else:
        def listed(title: str, items: set[str]) -> None:
            ordered = sorted(items)
            lines.append(f"{title} ({len(ordered)}):")
            lines.append("")
            lines.extend(f"- `{item}`" for item in ordered[:limit])
            if not ordered:
                lines.append("- none")
            if len(ordered) > limit:
                lines.append(f"- and {len(ordered) - limit} more")
            lines.append("")
        lines.append("This plan uses the pull request diff to select test projects. Architecture guards, Core-only "
                     "and Generated maps are separate jobs. A missed dependency may first surface after merge, "
                     "when a push to `main` runs all PR-tier shards.")
        lines.append("")
        listed("Changed projects", decision.changed_projects)
        if decision.placed_elsewhere:
            listed("Paths no project owns, counted for the projects that read them", set(decision.placed_elsewhere))
        listed("Selected test projects", _selected_projects(matrices))
        if build_proof:
            lines.append("No PR-tier test is affected, but the change reaches a solution project that neither "
                         "Architecture guards nor Core-only builds, so one PR shard is kept, cut to its quickest "
                         "project, to build the solution.")
            lines.append("")
    for name, total in totals.items():
        if total["include"]:
            lines.append(f"- {name}: {len(matrices[name]['include'])} of {len(total['include'])} shards")
    return "\n".join(lines) + "\n\n"


# #6604: only these worker-process methods in this audited ETL tree are deferred.
ETL_PROJECT = "extensions/Etl/tests/Tests/Elsa.Etl.Tests.csproj"
ETL_TREE = "fb0da42913e61e72e0199b16d2fab5ca0fd4c7f7"
ETL_WORKER_METHODS = (
    "Two_http_worker_processes_recover_each_durable_boundary",
    "Two_http_worker_processes_retry_error_route_after_main_ack_without_early_dispatch_or_double_accounting",
    "Two_http_worker_processes_honor_source_retry_after_before_capturing_the_page",
    "Two_http_worker_processes_replay_a_lost_response_with_stable_body_and_effect",
    "Continuous_worker_processes_resume_from_the_durable_cursor_after_a_kill",
    "Continuous_worker_processes_killed_repeatedly_keep_a_bounded_window_and_every_record_once",
)


def defer_etl_worker_tests(entries: list[dict], base: str | None, head: str | None) -> None:
    scheduled = [entry for entry in entries if ETL_PROJECT in entry["whole"]]
    if not scheduled or not base or not head:
        return
    # Include both sides so changing *back* to the qualified tree also receives the full test run.
    trees = subprocess.run(["git", "rev-parse", f"{base}:extensions/Etl", f"{head}:extensions/Etl"],
                           capture_output=True, text=True)
    if trees.returncode or trees.stdout.splitlines() != [ETL_TREE, ETL_TREE]:
        return
    test_filter = "&".join(f"FullyQualifiedName!=Elsa.Etl.Tests.EtlRuntimeJourneyTests.{name}"
                           for name in ETL_WORKER_METHODS)
    for entry in scheduled:
        entry["wholeTestFilters"] = {ETL_PROJECT: test_filter}


def run_select(args: argparse.Namespace, fetch: Callable[[str], object] = gh_fetch,
               decide: Callable[..., affected_tests.Decision] = affected_tests.compute) -> int:
    with open(args.manifest, encoding="utf-8") as handle:
        manifest = load(handle.read())
    if args.base and switch_turned_on(git_show(args.base, MANIFEST), manifest):
        try:
            required = ruleset_requires(FULL_TIER_CONTEXT, fetch)
        except (subprocess.CalledProcessError, OSError, json.JSONDecodeError) as error:
            print(f"test_tiers: could not read the rulesets to verify the switch: {error}", file=sys.stderr)
            return 1
        if not required:
            print(f"test_tiers: this change sets integrationLeavesPrTier to true, but ruleset {RULESET} does not "
                  f"require `{FULL_TIER_CONTEXT}`. Integration-tier projects may leave the PR tier only after the full "
                  f"tier is a required check (FR-011). Ask an admin to add it, then re-run.", file=sys.stderr)
            return 1
    decision = None
    if getattr(args, "event", None) == "pull_request":
        decision = decide(args.base, args.head, always_run=set(manifest.get("ownJobs", {})))
    keep = decision.keeps if decision else _all
    matrices = select(manifest, args.tier, keep)
    build_proof = bool(decision and decision.unbuilt and not matrices["pr"]["include"]
                       and args.tier in ("pr", "push", "nightly"))
    if build_proof:
        matrices = select(manifest, args.tier, keep, build_proof=True)
    if decision is not None and args.tier == "pr":
        mark_focused_builds(manifest, matrices["pr"]["include"])
        defer_etl_worker_tests(matrices["pr"]["include"], args.base, args.head)
    if args.github_output:
        with open(args.github_output, "a", encoding="utf-8") as output:
            for name, matrix in matrices.items():
                output.write(f"{name}_matrix={json.dumps(matrix, separators=(',', ':'))}\n")
                output.write(f"{name}_count={len(matrix['include'])}\n")
    if args.summary:
        with open(args.summary, "a", encoding="utf-8") as summary:
            summary.write(affected_summary(decision, matrices, select(manifest, args.tier), build_proof))
            summary.write(summary_table(matrices))
    print(json.dumps({name: len(matrix["include"]) for name, matrix in matrices.items()}))
    return 0


# Workflow and documentation guards (FR-003, FR-007, FR-024, FR-025) -------------------------------------------------

CI = ".github/workflows/ci.yml"
CI_FULL = CI  # Both required aggregates now live in the same workflow.
MERGING = "docs/contributing/merging.md"
DOCS_ANCHOR = "merging.md#ci-tiers"
SKILLS = [".claude/skills/elsa-auto-review-merge/SKILL.md", ".claude/skills/elsa-quality-fix/SKILL.md",
          ".claude/skills/speckit-implement/SKILL.md", ".claude/skills/elsa-add-unit-tests/SKILL.md"]
DISPATCH = "gh workflow run ci.yml --ref <branch> -f tier=full"
# Spec 1251: the local affected-tests command, its documentation section, and what must point at it.
LOCAL_COMMAND = "tools/ci/local_tests.py"
LOCAL_ANCHOR = "merging.md#local-affected-tests"
LOCAL_POINTERS = [".claude/skills/elsa-auto-review-merge/SKILL.md", "docs/skills/catalog.md"]


def _jobs(text: str) -> dict[str, str]:
    """Top-level job blocks of a workflow, by key. A text scan: the runners carry no YAML library."""
    body = text.split("\njobs:\n", 1)[1] if "\njobs:\n" in text else ""
    blocks = re.split(r"^  ([A-Za-z0-9_-]+):[ \t]*\n", body, flags=re.M)
    return {blocks[i]: blocks[i + 1] for i in range(1, len(blocks) - 1, 2)}


def _job_name(block: str) -> str:
    match = re.search(r"^    name:\s*(.+)$", block, re.M)
    return match.group(1).strip().strip('"') if match else ""


# Only pull requests to main start CI by themselves (spec 1251). A pull request into an initiative branch carries the
# local affected-tests summary instead, and CI is started by hand on the initiative branch
# (docs/contributing/merging.md#ci-tiers); no other base joins without a change here.
PR_BASES = ("main",)


def _pr_bases(trigger: str) -> list[str]:
    block = re.search(r"^  pull_request:[ \t]*\n((?:    .*\n)+)", trigger, re.M)
    branches = re.search(r"^    branches:[ \t]*\n((?:      - .*\n)+)", block.group(1), re.M) if block else None
    return [line.strip()[2:].strip() for line in branches.group(1).splitlines()] if branches else []


MAPS_CONTEXT = "Generated maps fresh"
STUB_IF = "if: ${{ !cancelled() && github.event_name == 'pull_request' }}"
BUILD_NEEDS = ("plan-tiers", "pr-shard", "architecture-guards", "core-only", "generated-maps", "plan-scope",
               "studio-lint-and-test")


def check_workflows(ci: str, ci_full: str) -> list[str]:
    """A required context must never be skippable, and no labeled trigger may sit on a required workflow (research R8).
    The merge_group trigger is required: main lands through a merge queue, and an entry whose `Build & test` never
    reports is dropped when the queue times out (#3786).
    Lean CI: `Build & test` is the one gate; `Full tier` and `Generated maps fresh` are stubs until main-2 drops them."""
    problems = []
    bases = _pr_bases(ci.split("\njobs:\n", 1)[0] + "\n")
    if sorted(bases) != sorted(PR_BASES):
        problems.append(f"{CI}: `pull_request.branches` must be exactly {', '.join(PR_BASES)} (found "
                        f"{', '.join(bases) or 'none'}): CI starts by itself only for main; an initiative branch is run "
                        f"by hand")
    trigger = ci.split("\njobs:\n", 1)[0] + "\n"
    if not re.search(r"^  merge_group:[ \t]*\n    types: \[checks_requested\]", trigger, re.M):
        problems.append(f"{CI}: needs a `merge_group` trigger with `types: [checks_requested]`; without it no "
                        f"merge-queue entry ever reports `Build & test`")
    build = [block for block in _jobs(ci).values() if _job_name(block) == "Build & test" or "'Build & test'" in _job_name(block)]
    if len(build) != 1:
        problems.append(f"{CI}: expected exactly one job named `Build & test`, found {len(build)}")
    else:
        block = build[0]
        if not any(condition in block for condition in (
                "if: ${{ !cancelled() }}",
                "if: ${{ !cancelled() && (github.event_name != 'workflow_dispatch' || inputs.suite == 'ci') }}")):
            problems.append(f"{CI}: `Build & test` must run with `if: ${{{{ !cancelled() }}}}` so it always reports")
        needs = re.search(r"^    needs:\s*\[([^\]]*)\]", block, re.M)
        for job in BUILD_NEEDS:
            if not needs or job not in [n.strip() for n in needs.group(1).split(",")]:
                problems.append(f"{CI}: `Build & test` must need `{job}`")
        # Lean CI: the Studio frontend checks are the one Studio proof in the gate, checked before the docs-only fast path
        # (a documentation-only change can still touch Studio); generated maps runs on every pull request, so it is too.
        for key, source in {"SCOPE": "needs.plan-scope.result", "STUDIO_SELECTED": "needs.plan-scope.outputs.studio",
                            "STUDIO_FRONTEND": "needs.studio-lint-and-test.result",
                            "MAPS": "needs.generated-maps.result"}.items():
            if f"{key}: ${{{{ {source} }}}}" not in block:
                problems.append(f"{CI}: Build & test must consume {key} from {source}")
        maps_step = re.search(r"^      - name: Verify the generated maps\n        if: (.*)$", block, re.M)
        if maps_step and set(maps_step.group(1).split(" || ")) != {
                "github.event_name == 'pull_request'", "github.event_name == 'merge_group'"}:
            problems.append(f"{CI}: Build & test must verify the generated maps on pull requests and merge-queue entries")
        docs_only = block.find("DOCS_ONLY")
        for key in ("STUDIO_FRONTEND", "MAPS"):
            if docs_only >= 0 and block.find(f"{key}: ") > docs_only:
                problems.append(f"{CI}: Build & test must check {key} before the docs-only fast path")
    # Lean CI: `Full tier` and `Generated maps fresh` are pass-through stubs that keep the two required contexts reporting
    # on every pull request until ruleset main-2 drops them. A stub needs nothing, so nothing can leave it skipped.
    for context in (FULL_TIER_CONTEXT, MAPS_CONTEXT):
        stubs = [block for block in _jobs(ci_full if context == FULL_TIER_CONTEXT else ci).values()
                 if _job_name(block) == context]
        if len(stubs) != 1:
            problems.append(f"{CI}: expected exactly one job named `{context}`, found {len(stubs)}")
            continue
        if STUB_IF not in stubs[0] or re.search(r"^    needs:", stubs[0], re.M):
            problems.append(f"{CI}: the `{context}` stub must run with `{STUB_IF}` and need nothing, so it always reports "
                            f"on a pull request")
    # A second suite on the same commit makes GitHub wait for the required contexts again, and repeats the whole run.
    if "ready_for_review" in "\n".join(line.split("#", 1)[0] for line in trigger.splitlines()):
        problems.append(f"{CI}: marking a PR ready must not start another run of the same commit")
    # #3708: the latest ready suite must execute all required contexts, not rename/skip
    # the PR tier and maps while leaving their green results in an earlier draft suite.
    for job in ("plan-tiers", "build-and-test", "generated-maps", "generated-maps-fresh", "full-tier"):
        block = _jobs(ci).get(job) or _jobs(ci_full).get(job, "")
        if not block:
            problems.append(f"{CI}: missing `{job}` required for complete ready runs")
        # A folded/quoted scalar may put the exclusion on a continuation line.
        # Stop at the next job-level field; step-level conditions are unrelated.
        for field in ("name", "if"):
            match = re.search(rf"^    {field}:[ \t]*(.*)$", block, re.M)
            if not match:
                continue
            value = [match.group(1)]
            for line in block[match.end():].splitlines():
                if line.strip() and len(line) - len(line.lstrip()) <= 4:
                    break
                if line.strip() and not line.lstrip().startswith("#"):
                    value.append(line.strip())
            if "ready_for_review" in " ".join(value):
                problems.append(f"{CI}: `{job}` must run unchanged on the ready transition")
                break
    concurrency = ci.split("\njobs:\n", 1)[0]
    if re.search(r"^.*ready_for_review.*(?:'ready'|'head').*$", concurrency, re.M):
        problems.append(f"{CI}: ready and head events must share one PR concurrency group")
    for path, text in ((CI, ci), (CI_FULL, ci_full)):
        # Comments explain why there is no label trigger; only YAML outside them counts.
        trigger = "\n".join(line.split("#", 1)[0] for line in text.split("\njobs:\n", 1)[0].splitlines())
        if re.search(r"\blabeled\b", trigger):
            problems.append(f"{path}: a `labeled` trigger on a workflow that reports a required check lets any label cancel a real run")
    return problems


def check_docs(read: Callable[[str], str | None]) -> list[str]:
    """The CI tiers section exists, the PR-driving skills link to it, and its literals match the workflows."""
    problems = []
    merging = read(MERGING) or ""
    section = merging.split("## CI tiers", 1)[1].split("\n## ", 1)[0] if "## CI tiers" in merging else None
    if section is None:
        problems.append(f"{MERGING}: no `## CI tiers` section")
    else:
        for literal in (DISPATCH, "PR tier", "full tier", "gh pr ready", "draft", MANIFEST):
            if literal.lower() not in section.lower():
                problems.append(f"{MERGING}#ci-tiers does not mention `{literal}`")
    for skill in SKILLS:
        text = read(skill)
        if text is None or DOCS_ANCHOR not in text:
            problems.append(f"{skill}: no link to docs/contributing/{DOCS_ANCHOR}")
    if "## Local affected tests" not in merging:
        problems.append(f"{MERGING}: no `## Local affected tests` section")
    elif LOCAL_COMMAND not in merging.split("## Local affected tests", 1)[1].split("\n## ", 1)[0]:
        problems.append(f"{MERGING}#local-affected-tests does not mention `{LOCAL_COMMAND}`")
    for pointer in LOCAL_POINTERS:
        text = read(pointer) or ""
        if LOCAL_COMMAND not in text or LOCAL_ANCHOR not in text:
            problems.append(f"{pointer}: no `{LOCAL_COMMAND}` with a link to docs/contributing/{LOCAL_ANCHOR}")
    ci = read(CI) or ""
    if not re.search(r"^      tier:\n(?:        .*\n)*?        options: \[full, pr\]", ci, re.M):
        problems.append(f"{CI}: the workflow_dispatch input `tier` with options [full, pr] is what `{DISPATCH}` relies on")
    return problems


def _read_file(path: str) -> str | None:
    try:
        with open(path, encoding="utf-8") as handle:
            return handle.read()
    except OSError:
        return None


# Self-test -----------------------------------------------------------------------------------------------------------

def _fixture(switch: bool = False) -> dict:
    split = "t/Big/Big.Tests.csproj"
    return {
        "schema": 1,
        "integrationLeavesPrTier": switch,
        "projects": [],
        "splits": {split: {"groups": [
            {"name": "big-a", "classes": ["Big.Tests.Alpha", "Big.Tests.Beta"]},
            {"name": "big-rest", "rest": True}]}},
        "shards": {
            "pr": [{"name": "pr-1", "units": ["t/A/A.Tests.csproj", "t/B/B.Tests.csproj"]},
                   {"name": "pr-2", "units": [f"{split}#big-a"]}],
            "integration": [{"name": "int-1", "units": [f"{split}#big-rest", "t/C/C.Tests.csproj"]}],
            "containers": [{"name": "ef-1", "suites": ["db", "secrets-ef-composition"]}],
        },
        "containerSuites": [{"suite": "db", "project": "t/Db/Db.Tests.csproj", "require": ""}],
        "secretsCompositionSuite": {"suite": "secrets-ef-composition", "project": "t/S/S.Tests.csproj"},
        "quarantine": [],
    }


def _ruleset_fetch(required: list[str]) -> Callable[[str], object]:
    def fetch(path: str) -> object:
        if path == "rulesets":
            return [{"id": 7, "name": RULESET}]
        return {"rules": [{"type": "required_status_checks",
                           "parameters": {"required_status_checks": [{"context": c} for c in required]}}]}
    return fetch


def self_test() -> int:
    failures: list[str] = []

    def check(name: str, condition: bool) -> None:
        if not condition:
            failures.append(name)

    m = select(_fixture(), "pr")
    check("pr: two shards", [e["shard"] for e in m["pr"]["include"]] == ["pr-1", "pr-2"])
    check("pr: whole projects run together", m["pr"]["include"][0]["whole"] == ["t/A/A.Tests.csproj", "t/B/B.Tests.csproj"])
    check("pr: split group filter",
          m["pr"]["include"][1]["split"] == [{"project": "t/Big/Big.Tests.csproj", "group": "big-a",
                                              "filter": "FullyQualifiedName~Big.Tests.Alpha.|FullyQualifiedName~Big.Tests.Beta."}])
    check("pr: no full-tier matrices", not m["integration"]["include"] and not m["container"]["include"])

    m = select(_fixture(), "full")
    rest = m["integration"]["include"][0]["split"][0]
    check("full: rest group negates its siblings",
          rest["filter"] == "FullyQualifiedName!~Big.Tests.Alpha.&FullyQualifiedName!~Big.Tests.Beta.")
    check("full: whole project beside a split unit", m["integration"]["include"][0]["whole"] == ["t/C/C.Tests.csproj"])
    check("full: container shard carries the suite and the Secrets proof",
          m["container"]["include"] == [{"shard": "ef-1", "suites": [{"suite": "db", "project": "t/Db/Db.Tests.csproj",
                                                                       "require": ""}], "secrets": True,
                                         "secretsProject": "t/S/S.Tests.csproj"}])
    check("full: no PR matrix", not m["pr"]["include"])

    check("push, switch off: no integration shards", not select(_fixture(False), "push")["integration"]["include"])
    check("push, switch on: integration shards", len(select(_fixture(True), "push")["integration"]["include"]) == 1)
    check("push: no containers", not select(_fixture(True), "push")["container"]["include"])
    check("nightly: containers", len(select(_fixture(), "nightly")["container"]["include"]) == 1)

    # Affected-only selection on pull requests (#3787).
    only = lambda *projects: (lambda project: project in projects)  # noqa: E731
    m = select(_fixture(), "pr", only("t/B/B.Tests.csproj"))
    check("affected: an unaffected unit is dropped from its shard",
          [(e["shard"], e["whole"]) for e in m["pr"]["include"]] == [("pr-1", ["t/B/B.Tests.csproj"])])
    m = select(_fixture(), "full", only("t/Big/Big.Tests.csproj"))
    check("affected: a split group follows its project",
          [e["shard"] for e in m["integration"]["include"]] == ["int-1"]
          and m["integration"]["include"][0]["whole"] == [] and len(m["integration"]["include"][0]["split"]) == 1)
    check("affected: a container shard with no affected suite is dropped", not m["container"]["include"])
    m = select(_fixture(), "full", only("t/S/S.Tests.csproj"))
    check("affected: the Secrets proof follows its project",
          m["container"]["include"] == [{"shard": "ef-1", "suites": [], "secrets": True,
                                         "secretsProject": "t/S/S.Tests.csproj"}])
    m = select(_fixture(), "full", only("t/Db/Db.Tests.csproj"))
    check("affected: a suite follows its project", [s["suite"] for s in m["container"]["include"][0]["suites"]] == ["db"]
          and not m["container"]["include"][0]["secrets"])
    m = select(_fixture(), "full", only())
    check("affected: nothing affected leaves empty matrices",
          all(not matrix["include"] for matrix in m.values()))
    m = select(_fixture() | {"projects": [{"project": "t/A/A.Tests.csproj", "medianMinutes": 2.0},
                                          {"project": "t/B/B.Tests.csproj", "medianMinutes": 0.1}]},
               "pr", only(), build_proof=True)
    check("affected: the build proof keeps one shard, cut to its quickest whole project",
          [(e["shard"], e["whole"], e["split"]) for e in m["pr"]["include"]] == [("pr-1", ["t/B/B.Tests.csproj"], [])])
    m = select(_fixture(), "pr", only("t/A/A.Tests.csproj"), build_proof=True)
    check("affected: no build proof when a PR shard already builds the solution",
          [e["whole"] for e in m["pr"]["include"]] == [["t/A/A.Tests.csproj"]])

    def selected(event: str, decision: affected_tests.Decision, tier: str = "full") -> tuple[dict, list[str], str]:
        with tempfile.TemporaryDirectory() as scratch:
            manifest, output, summary = (os.path.join(scratch, name) for name in ("m.json", "out", "summary"))
            with open(manifest, "w", encoding="utf-8") as handle:
                fixture = _fixture(True)
                first = fixture["shards"]["pr"][0]
                first["qualifiedBuildRootsSha256"] = build_roots_digest(first["units"])
                json.dump(fixture, handle)
            calls: list[str] = []
            args = argparse.Namespace(manifest=manifest, tier=tier, base=None, head="h", event=event,
                                      github_output=output, summary=summary)
            with contextlib.redirect_stdout(io.StringIO()):
                run_select(args, decide=lambda *a, **k: calls.append(event) or decision)
            with open(output, encoding="utf-8") as handle:
                outputs = dict(line.split("=", 1) for line in handle.read().splitlines())
            with open(summary, encoding="utf-8") as handle:
                return outputs, calls, handle.read()

    known = {"t/A/A.Tests.csproj", "t/B/B.Tests.csproj", "t/C/C.Tests.csproj", "t/Big/Big.Tests.csproj",
             "t/Db/Db.Tests.csproj", "t/S/S.Tests.csproj"}
    broad = affected_tests.Decision(True, "shared input")
    outputs, _, _ = selected("pull_request", broad, "pr")
    entries = json.loads(outputs["pr_matrix"])["include"]
    check("the second scheduled shard can supply the full compile while the first builds its qualified roots",
          entries[0].pop("buildSelectedProjects", False) and entries == select(_fixture(True), "pr")["pr"]["include"])
    for event in ("push", "schedule", "merge_group", "workflow_dispatch"):
        outputs, _, _ = selected(event, broad, "pr")
        check(f"{event} keeps the original full builds", json.loads(outputs["pr_matrix"])["include"] == entries)
    fixture = _fixture()
    first, second = fixture["shards"]["pr"]
    second["units"] = ["t/C/C.Tests.csproj"]
    for shard in (first, second):
        shard["qualifiedBuildRootsSha256"] = build_roots_digest(shard["units"])
    for keep, expected in [(_all, [False, True]), (only("t/C/C.Tests.csproj"), [False]),
                           (only("t/B/B.Tests.csproj", "t/C/C.Tests.csproj"), [False, True]), (only(), [])]:
        entries = select(fixture, "pr", keep)["pr"]["include"]
        mark_focused_builds(fixture, entries)
        check("only exact root sets can focus and at least one selected shard always builds the solution",
              [entry.get("buildSelectedProjects", False) for entry in entries] == expected)
    nothing = affected_tests.Decision(False, "affected projects only", {"src/X/X.csproj"}, {"src/X/X.csproj"},
                                      known=known)
    outputs, _, summary = selected("pull_request", nothing, "pr")
    check("run_select: a PR tier that affects nothing writes pr_count=0",
          outputs.get("pr_count") == "0" and outputs.get("pr_matrix") == '{"include":[]}'
          and "build the solution" not in summary)
    unbuilt = affected_tests.Decision(False, "affected projects only", {"src/X/X.csproj"}, {"src/X/X.csproj"},
                                      unbuilt={"src/X/X.csproj"}, known=known)
    outputs, _, summary = selected("pull_request", unbuilt, "pr")
    check("run_select: an unbuilt solution project keeps one build-proof shard and says so",
          outputs.get("pr_count") == "1" and "build the solution" in summary)
    outputs, calls, summary = selected("pull_request", nothing)
    check("run_select: a pull request that affects nothing writes zero counts",
          outputs.get("integration_count") == "0" and outputs.get("container_count") == "0"
          and outputs.get("integration_matrix") == '{"include":[]}' and calls == ["pull_request"])
    check("run_select: the summary names the changed projects and the shard counts",
          "`src/X/X.csproj`" in summary and "integration: 0 of 1 shards" in summary)
    for event in ("merge_group", "push", "schedule", "workflow_dispatch"):
        outputs, calls, summary = selected(event, nothing)
        check(f"run_select: {event} selects everything without diffing",
              outputs.get("integration_count") == "1" and outputs.get("container_count") == "1" and not calls)
    outputs, _, summary = selected("pull_request", affected_tests.Decision(True, "`global.json` is a shared build input"))
    check("run_select: a select-everything decision keeps every shard and says why",
          outputs.get("integration_count") == "1" and "global.json" in summary)

    for name, mutate in [
        ("whole split project refused", lambda f: f["shards"]["pr"][0]["units"].append("t/Big/Big.Tests.csproj")),
        ("unknown group refused", lambda f: f["shards"]["pr"][0]["units"].append("t/Big/Big.Tests.csproj#nope")),
        ("unknown suite refused", lambda f: f["shards"]["containers"][0]["suites"].append("ghost")),
    ]:
        fixture = _fixture()
        mutate(fixture)
        try:
            select(fixture, "full" if "suite" in name else "pr")
            failures.append(name)
        except ManifestError:
            pass
    for name, text in [("malformed JSON refused", "{"), ("wrong schema refused", '{"schema": 2}')]:
        try:
            load(text)
            failures.append(name)
        except ManifestError:
            pass

    on = _fixture(True)
    check("switch: unchanged true is not a turn-on", not switch_turned_on(json.dumps(_fixture(True)), on))
    check("switch: false to true is a turn-on", switch_turned_on(json.dumps(_fixture(False)), on))
    check("switch: off is never a turn-on", not switch_turned_on(None, _fixture(False)))
    check("ruleset: missing Full tier refuses", not ruleset_requires(FULL_TIER_CONTEXT, _ruleset_fetch(["Build & test"])))
    check("ruleset: present Full tier allows",
          ruleset_requires(FULL_TIER_CONTEXT, _ruleset_fetch(["Build & test", FULL_TIER_CONTEXT])))

    entry = job_entry(_fixture() | {"projects": [{"project": "t/A/A.Tests.csproj"}]}, "core-only",
                      slnf_projects('{"solution": {"projects": ["src\\\\A\\\\A.csproj", "t\\\\A\\\\A.Tests.csproj"]}}'))
    check("job entry: keeps only test projects, with forward slashes",
          entry == {"shard": "core-only", "whole": ["t/A/A.Tests.csproj"], "split": []})

    good_ci = ("on:\n  pull_request:\n    branches:\n      - main\n"
               "  merge_group:\n    types: [checks_requested]\njobs:\n  plan-tiers:\n    name: Plan tiers\n"
               "  generated-maps:\n    name: Generated maps\n"
               f"  generated-maps-fresh:\n    name: Generated maps fresh\n    {STUB_IF}\n    steps:\n      - run: echo stub\n"
               "  build-and-test:\n    name: Build & test\n"
               "    needs: [plan-tiers, pr-shard, architecture-guards, core-only, generated-maps, plan-scope, studio-lint-and-test]\n    if: ${{ !cancelled() }}\n")
    good_ci += ("    steps:\n      - name: Studio frontend\n        env:\n"
                "          SCOPE: ${{ needs.plan-scope.result }}\n"
                "          STUDIO_SELECTED: ${{ needs.plan-scope.outputs.studio }}\n"
                "          STUDIO_FRONTEND: ${{ needs.studio-lint-and-test.result }}\n"
                "      - name: Verify the generated maps\n"
                "        if: github.event_name == 'pull_request' || github.event_name == 'merge_group'\n        env:\n"
                "          MAPS: ${{ needs.generated-maps.result }}\n"
                "      - name: PR tier\n        env:\n"
                "          DOCS_ONLY: ${{ needs.plan-tiers.outputs.docs_only }}\n")
    good_full = ("on:\n  pull_request:\n    types: [opened, reopened, synchronize, ready_for_review]\njobs:\n  full-tier:\n"
                 f"    name: Full tier\n    {STUB_IF}\n    steps:\n      - run: echo stub\n")
    check("workflows: the real shape passes", not check_workflows(good_ci, good_full))
    check("workflows: a missing merge_group trigger fails",
          bool(check_workflows(good_ci.replace("  merge_group:\n    types: [checks_requested]\n", ""), good_full)))
    check("workflows: generated maps left unchecked in the merge queue fails",
          bool(check_workflows(good_ci.replace(" || github.event_name == 'merge_group'", ""), good_full)))
    check("workflows: a maps condition that can never hold fails",
          bool(check_workflows(good_ci.replace(" || github.event_name == 'merge_group'",
                                               " && github.event_name == 'merge_group'"), good_full)))
    check("workflows: a second run on the ready transition fails",
          bool(check_workflows(good_ci.replace("    branches:\n", "    types: [opened, ready_for_review]\n    branches:\n", 1),
                               good_full)))
    check("workflows: pull requests to an initiative branch must not start CI",
          bool(check_workflows(good_ci.replace("      - main\n", "      - main\n      - 'initiative/**'\n", 1), good_full)))
    check("workflows: pull requests to main must run CI",
          bool(check_workflows(good_ci.replace("      - main\n", "", 1), good_full)))
    check("workflows: no other pull-request base joins unnoticed",
          bool(check_workflows(good_ci.replace("      - main\n", "      - main\n      - 'release/**'\n", 1), good_full)))
    check("workflows: a skippable Build & test fails",
          bool(check_workflows(good_ci.replace("if: ${{ !cancelled() }}", "if: ${{ needs.x.outputs.y }}"), good_full)))
    check("workflows: a ready-only skip of the required PR context fails",
          bool(check_workflows(good_ci.replace("if: ${{ !cancelled() }}",
               "if: ${{ !cancelled() && github.event.action != 'ready_for_review' }}"), good_full)))
    check("workflows: ready cannot rename or skip maps",
          bool(check_workflows(good_ci.replace("    name: Generated maps\n",
               "    name: Generated maps\n    if: github.event.action != 'ready_for_review'\n"), good_full)))
    check("workflows: a folded ready-only maps skip fails",
          bool(check_workflows(good_ci.replace("    name: Generated maps\n",
               "    name: Generated maps\n    if: >-\n"
               "      github.event.action != 'ready_for_review' && github.event_name == 'pull_request'\n"), good_full)))
    check("workflows: a multiline ready-only maps name fails",
          bool(check_workflows(good_ci.replace("    name: Generated maps\n",
               "    name: >-\n      ${{ github.event.action == 'ready_for_review'\n"
               "        && 'Maps already requested' || 'Generated maps' }}\n"), good_full)))
    check("workflows: ready cannot skip the PR-tier plan",
          bool(check_workflows(good_ci.replace("  plan-tiers:\n", "  plan-tiers:\n    if: github.event.action != 'ready_for_review'\n"), good_full)))
    check("workflows: deleting maps cannot leave a required context missing",
          bool(check_workflows(good_ci.replace("  generated-maps:\n    name: Generated maps\n", ""), good_full)))
    check("workflows: ready and pushes cannot leave superseded runs in separate groups",
          bool(check_workflows("concurrency:\n  group: ${{ github.event.action == 'ready_for_review' && 'ready' || 'head' }}\n"
               + good_ci, good_full)))
    check("workflows: Build & test without the shards fails",
          bool(check_workflows(good_ci.replace("pr-shard, ", ""), good_full)))
    check("workflows: Build & test without the generated maps fails",
          bool(check_workflows(good_ci.replace("generated-maps, plan-scope", "plan-scope"), good_full)))
    check("workflows: a Studio frontend result replaced by a constant green fails",
          bool(check_workflows(good_ci.replace("${{ needs.studio-lint-and-test.result }}", "success"), good_full)))
    check("workflows: a maps result replaced by a constant green fails",
          bool(check_workflows(good_ci.replace("${{ needs.generated-maps.result }}", "success"), good_full)))
    check("workflows: a docs-only return before the Studio and maps checks fails",
          bool(check_workflows(good_ci.replace("    steps:", "    # DOCS_ONLY premature return\n    steps:"), good_full)))
    check("workflows: a comment that mentions `labeled` is not a trigger",
          not check_workflows(good_ci, "# There is no `labeled` trigger here.\n" + good_full))
    check("workflows: a labeled trigger fails",
          bool(check_workflows(good_ci, good_full.replace("ready_for_review]", "ready_for_review, labeled]"))))
    check("workflows: a Full tier stub that needs a job fails",
          bool(check_workflows(good_ci, good_full.replace("    name: Full tier\n", "    name: Full tier\n    needs: [plan-full]\n"))))
    check("workflows: a Full tier stub that skips on pull requests fails",
          bool(check_workflows(good_ci, good_full.replace(STUB_IF, "if: github.event_name == 'schedule'"))))
    check("workflows: a missing Full tier fails",
          bool(check_workflows(good_ci, good_full.replace("    name: Full tier\n", "    name: Full tier (nightly)\n"))))
    check("workflows: a missing Generated maps fresh stub fails",
          bool(check_workflows(good_ci.replace("    name: Generated maps fresh\n", "    name: Maps stub\n"), good_full)))
    check("workflows: a Generated maps fresh stub that needs a job fails",
          bool(check_workflows(good_ci.replace("    name: Generated maps fresh\n",
                                               "    name: Generated maps fresh\n    needs: [generated-maps]\n"), good_full)))

    docs = {
        MERGING: f"# Merging\n\n## CI tiers\n\nThe PR tier and the full tier, per {MANIFEST}. Open a draft, then "
                 f"`gh pr ready <n>`. Run `{DISPATCH}`.\n\n## Local affected tests\n\nRun `python {LOCAL_COMMAND}`.\n\n"
                 "## Review and merge\n",
        CI: "      tier:\n        description: Which tier\n        type: choice\n        options: [full, pr]\n",
        **{skill: f"See [CI tiers](../../../docs/contributing/{DOCS_ANCHOR})." for skill in SKILLS},
    }
    local_pointer = f" Run `python {LOCAL_COMMAND}` ([local affected tests](docs/contributing/{LOCAL_ANCHOR}))."
    for pointer in LOCAL_POINTERS:
        docs[pointer] = docs.get(pointer, "") + local_pointer
    check("docs: the real shape passes", not check_docs(docs.get))
    check("docs: a missing skill link fails",
          bool(check_docs(lambda p: "no link" if p == SKILLS[1] else docs.get(p))))
    check("docs: a renamed dispatch option fails",
          bool(check_docs(lambda p: docs[CI].replace("[full, pr]", "[everything, pr]") if p == CI else docs.get(p))))
    check("docs: a missing section fails", bool(check_docs(lambda p: "# Merging\n" if p == MERGING else docs.get(p))))
    check("docs: a section without the dispatch command fails",
          bool(check_docs(lambda p: docs[MERGING].replace(DISPATCH, "run it by hand") if p == MERGING else docs.get(p))))
    for pointer in LOCAL_POINTERS:
        check(f"docs: {pointer} without the local command fails",
              bool(check_docs(lambda p, gone=pointer: docs[gone].replace(local_pointer, "") if p == gone else docs.get(p))))
        check(f"docs: {pointer} naming the command without the link fails",
              bool(check_docs(lambda p, gone=pointer: docs[gone].replace(LOCAL_ANCHOR, "merging.md") if p == gone else docs.get(p))))
    check("docs: a missing local affected tests section fails",
          bool(check_docs(lambda p: docs[MERGING].replace("## Local affected tests", "## Local runs") if p == MERGING else docs.get(p))))
    check("docs: a local section that does not name the command fails",
          bool(check_docs(lambda p: docs[MERGING].replace(LOCAL_COMMAND, "the script") if p == MERGING else docs.get(p))))

    for failure in failures:
        print(f"test_tiers self-test: {failure}", file=sys.stderr)
    if failures:
        return 1
    print("test_tiers self-test: all cases pass")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--self-test", action="store_true")
    sub = parser.add_subparsers(dest="command")
    sel = sub.add_parser("select")
    sel.add_argument("--tier", required=True, choices=["pr", "full", "push", "nightly"])
    sel.add_argument("--manifest", default=MANIFEST)
    sel.add_argument("--base")
    sel.add_argument("--head")
    sel.add_argument("--event", help="the GitHub event; only pull_request narrows the shards to affected projects")
    sel.add_argument("--github-output")
    sel.add_argument("--summary")
    ent = sub.add_parser("entry")
    ent.add_argument("--shard", required=True)
    ent.add_argument("--manifest", default=MANIFEST)
    source = ent.add_mutually_exclusive_group(required=True)
    source.add_argument("--slnf")
    source.add_argument("--project")
    sub.add_parser("check-workflows")
    sub.add_parser("check-docs")
    args = parser.parse_args()

    if args.self_test:
        return self_test()
    try:
        if args.command == "select":
            return run_select(args)
        if args.command == "entry":
            with open(args.manifest, encoding="utf-8") as handle:
                manifest = load(handle.read())
            projects = [args.project] if args.project else slnf_projects(_read_file(args.slnf) or "")
            print(json.dumps(job_entry(manifest, args.shard, projects)))
            return 0
        if args.command in ("check-workflows", "check-docs"):
            if args.command == "check-workflows":
                problems = check_workflows(_read_file(CI) or "", _read_file(CI_FULL) or "")
            else:
                problems = check_docs(_read_file)
            for problem in problems:
                print(f"test_tiers {args.command}: {problem}", file=sys.stderr)
            if not problems:
                print(f"test_tiers {args.command}: ok")
            return 1 if problems else 0
    except (ManifestError, OSError) as error:
        print(f"test_tiers: {error}", file=sys.stderr)
        return 1
    parser.print_usage(sys.stderr)
    return 2


if __name__ == "__main__":
    sys.exit(main())
