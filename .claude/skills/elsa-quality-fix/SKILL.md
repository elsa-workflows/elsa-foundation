---
name: "elsa-quality-fix"
description: "Run one pass of the recurring quality fixer: check for a reverted auto-fix PR, service open PRs labeled auto-fix, then claim one ready issue per Issue Bus Lite, fix it on an agent/claude branch, open a draft PR labeled auto-fix, review it to convergence, mark it ready with evidence, request review, and stop. The routine never merges; Code Review does. Use when the fixer routine fires or a user asks for one fixer pass."
argument-hint: "Optional issue number to take instead of picking one"
compatibility: "Requires elsa-foundation source, gh CLI, and the .NET SDK"
metadata:
  author: "elsa-foundation"
  source: "docs/skills/catalog.md#quality-fix-routine"
user-invocable: true
disable-model-invocation: false
---

## User Input

```text
$ARGUMENTS
```

## Outline

1. Read `docs/skills/catalog.md#quality-fix-routine`, `AGENTS.md#concurrent-work-claims`, and `docs/contributing/merging.md#pr-evidence`. Stop under an owner stand-down; use only the authorized `elsa-workflows-claude[bot]` with registered attribution after activation, never personal-account fallback for the routine.
2. Check `main` for a revert of a PR labeled `auto-fix` since `auto-merge-paused` was last removed from #2559; if one is new, add the label with a comment naming it.
3. Service only open PRs from `gh pr list --state open --label auto-fix` whose exact retained claim or recorded authorized continuation/handoff you can verify, fixing in new commits and replying `Fixed in <sha>` or `Won't fix: <reason>`; after 6 review rounds, comment `blocked: review loop exhausted` and add `needs:decision`. Stop when three remain open. Never approve or merge them.
4. Pick one eligible issue per the catalog rules (unassigned, sized S or M, not an epic, not blocked or `needs:decision`, not another worker's lane, no active valid exact claim or ambiguous ownership, no open PR, no freeze window over its paths or kind of work).
5. Claim it under Issue Bus Lite: post the canonical exact event, retain its URL/ID, and replay the race; if yours wins, remove `ready-for-agent`, reverify all guards, then set `status:in-progress` without assigning. If it loses, abandon only your claim by URL and stop.
6. Branch `agent/claude/<n>-<slug>` from `origin/main`, implement only the issue, build touched projects, run their test projects whole, run the generated-maps check (`-- check`), and never skip, disable or quarantine tests. If blocked, follow canonical blocked and exact-claim release steps.
7. Re-check for competing claims and new freeze windows before committing; then open a draft PR with `--draft --label auto-fix` and `Fixes #<n>` mapping each acceptance criterion to evidence, and comment `pr: <url>` on the issue. Run the review loop (`elsa-auto-review-merge` steps 2–6) on the draft until a round leaves no surviving findings. Once it converges and `Build & test` is green, post the evidence for that head as a PR comment, run `gh pr ready <n>`, and set `status:in-review` (`docs/contributing/merging.md#ci-tiers`). If the loop reaches its cap unconverged, do the same, with the findings still open listed in the evidence comment: Code Review never reviews a draft. Then go on to step 8, which requests review.
8. Unless #2559 is labeled `auto-merge-paused`, request review using the exact-head receipt (attributed after activation; legacy adapter optional) in `docs/contributing/merging.md#review-and-merge`, then stop. If the label is present, request no review. The existing merge actor (`elsa-workflows-review-bot[bot]`) may merge once the authorized independent exact-head review leaves no actionable findings and `Build & test` reports success on the exact head commit.

Report whether `auto-merge-paused` is set, PRs serviced, the issue picked, the PR opened, and whether review was requested.
