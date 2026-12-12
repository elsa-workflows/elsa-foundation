# Implementation Plan: Affected tests for local review loops

**Branch**: `agent/claude/1251-affected-tests-local-loop` | **Date**: 2026-12-02 | **Spec**: [spec.md](spec.md)

## Summary

Add one local command, `tools/ci/local_tests.py`, that reuses CI's selector (`tools/ci/affected_tests.py`) and tier manifest (`tools/ci/test-tiers.json`). It selects the PR-tier test projects a worktree's changes reach, restores in locked mode, builds them once under a machine-wide build slot, runs each with hang bounds, and prints a Markdown summary. The review skill and the contributor documentation point at it, and the existing `check-docs` guard enforces those links. Decisions are in [research.md](research.md); the command's surface is in [contracts/cli.md](contracts/cli.md).

## Technical Context

**Language/Version**: Python 3 (standard library only), as the other `tools/ci` scripts
**Primary Dependencies**: `git`, the .NET SDK, optionally `gh` (PR base) and `docker` (container suites)
**Storage**: lock files under the user's temp folder; results under `artifacts/local-tests/` (git-ignored)
**Testing**: `local_tests.py --self-test` and a new case in `affected_tests.py --self-test`, both run by `Plan tiers`. No .NET test is added.
**Target Platform**: Windows (PowerShell, Git Bash) and Linux
**Project Type**: repository tooling
**Constraints**: no new package or SDK; CI's selection must not change

## Constitution Check

- No product code, module, feature or extension point changes, so the module gates of the framework and Elsa constitutions do not apply.
- Testing gate: the tooling is covered by its self-test in CI, the same way `affected_tests.py` and `test_tiers.py` are. The xUnit-only rule is met because no .NET test is added.
- Source of truth: the command's behaviour is documented once, in `docs/contributing/merging.md`; the skill and the catalog link to it.

No violations.

## Project Structure

```text
tools/ci/local_tests.py          new: selection, slots, restore, build, run, summary, self-test
tools/ci/affected_tests.py       Tree.worktree can include untracked files; self-test case
tools/ci/test-tiers.json         optional localRun timeouts
tools/ci/test_tiers.py           check-docs: the links to the new section
.github/workflows/ci.yml         run local_tests.py --self-test in "Exercise the tier tooling"
docs/contributing/merging.md     new section "Local affected tests"
docs/skills/catalog.md           the auto-review loop and the merge gate name the command
.claude/skills/elsa-auto-review-merge/SKILL.md   step 5 names the command
```

## Phases

1. **Selection** (US1): base resolution, changed paths, tier split, "everything" refusal, `--select-only`.
2. **Slots and build** (US2, US3): slot leases, locked restore, stale lock-file report, `--update-locks`, one build.
3. **Run and summary** (US1, US2): per-project run with both timers, TRX counters, listed counts, quarantine, Markdown.
4. **Pointers and guard** (US4): documentation, skill, `check-docs`, CI self-test step.
5. **Proof**: replay PR #6409's diff (SC-001), three concurrent runs (SC-002), lock files unchanged (SC-004).
