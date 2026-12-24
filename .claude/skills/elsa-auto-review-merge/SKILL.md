---
name: "elsa-auto-review-merge"
description: "Review a branch or pull request to convergence with independent reviewers and adversarial verification, then post the gate evidence as a PR comment and request review; only the existing merge actor merges under the ordinary path, never on a PR it authored. Use when a branch or PR is complete enough to review, when review fixes need re-reviewing, or when a user asks to review and merge."
argument-hint: "Branch, PR number, or review focus"
compatibility: "Requires elsa-foundation source, gh CLI, and the .NET SDK"
metadata:
  author: "elsa-foundation"
  source: "docs/skills/catalog.md#auto-review-loop-then-merge"
user-invocable: true
disable-model-invocation: false
---

## User Input

```text
$ARGUMENTS
```

## Outline

1. Read `docs/skills/catalog.md#auto-review-loop-then-merge` and `docs/skills/catalog.md#merge-gate`, plus `docs/contributing/merging.md#review-and-merge` for the merge rules and `docs/contributing/merging.md#ci-tiers` for the two CI tiers. A PR you drive stays a draft while you work and while you run steps 2–6; mark it ready with `gh pr ready <n>` only once the loop ends (step 7), then request review. Draft and ready pull requests to `main` both run the PR tier; a pull request into an `initiative/*` branch starts no CI, and its test evidence is the local run of step 5. The full tier runs on the nightly schedule or on demand.
2. Scope the diff first: use the PR base from `gh pr view --json number,url,baseRefName,headRefName,isDraft`, else the merge base with `main`. For a stacked PR, review only the commits this PR adds on top of its base, and state which base was used.
3. Run independent reviewers over that diff, one per lens, without shared context: correctness, repo-standards conformance against `AGENTS.md` and both files under `.specify/memory/`, and spec/issue conformance where the branch names one.
4. Verify each finding adversarially against the code before acting: discard any claim without a specific line and a concrete failure scenario, and mutation-test a guard before trusting it.
5. Apply surviving findings, then run `python tools/ci/local_tests.py` (`docs/contributing/merging.md#local-affected-tests`): it restores in locked mode, builds once and runs the affected PR-tier suites as whole projects, queueing behind other sessions on the machine. Do not run `dotnet build` or `dotnet test` beside it, and put its summary in the evidence comment. When it names stale lock files, run it with `--update-locks` and commit them. When project references changed, commit the solution filters only when they change; the dependency map and the documentation maps are not committed.
6. Re-derive the diff and loop from step 3 until a round produces no surviving findings, or until the stated iteration cap; report a capped run as unconverged, not as a pass. A capped run still ends the loop: its findings still open go into the evidence comment, and step 7 marks it ready like a converged one, because Code Review never reviews a draft. When another skill runs this loop, that skill's own steps mark ready and request review.
7. Merge only through the Merge Gate and only as the existing merge actor (`elsa-workflows-review-bot[bot]`), on a PR you did not author, once an authorized independent exact-head review leaves no actionable findings and `Build & test` reports success on the exact head commit (Issue Bus Lite). As an author, once the loop ends (converged, or capped with the findings still open listed), post the evidence, run `gh pr ready <n>`, and record the exact-head review request under `docs/contributing/merging.md#review-and-merge` (legacy adapter optional). Exception: when the PR is an initiative proposal (its base is an `initiative/*` branch, or the branch of a proposal stacked on one), post the evidence and request the approvers in its approval plan instead of Code Review, and leave it a draft: the coordinator marks it ready at agreement and merges it after the pre-merge gate in `docs/contributing/initiatives.md` (a stacked child is merged into its parent by the parent's author). Code Review never merges an initiative proposal. The architectural judgement of a proposal is the approvers' two-phase `docs/skills/catalog.md#initiative-proposal-review`, not this delivery loop. Every other PR follows this step unchanged. For the gate: refusing is the default, the evidence comment must be posted on the PR first, and a red required check, a missing check run, a draft, or an unmerged base stops the merge even when the cause lies outside this branch.

Report scope, findings, discarded claims, and gate evidence. Do not merge without the posted PR comment, and never merge a PR you authored or committed to.
