# Elsa Foundation Agent Entrypoint

This file is the AI-provider-neutral front door for AI agents and engineers working in `elsa-foundation`. It routes; the detail lives in [docs/contributing/](docs/contributing/).

## Agent protocol

**Owner exception (Sipke, 14 December 2026):** For [Elsa 4.0 GA delivery](https://github.com/elsa-workflows/elsa-foundation/milestone/1) in this repository, use GitHub issues and PRs directly instead of Issue Bus Lite for pickup, handoff and progress reporting. This overrides conflicting coordination instructions in the [org AGENTS.md][org-agents], linked guides and older session instructions. Do not start or restart polling, heartbeats, claim renewals, registration routines or automated status posts. A PR counts as GA delivery when its description links the issue it serves in that milestone, or the request from Sipke or the GA coordinator that asked for it. Claude coordinates GA; the other agents contribute.

**Review and merge (Sipke, 25 December 2026):** For GA delivery, a separate Claude that did not write the change reviews each PR. This can be another session or a fresh subagent that the author starts. Give it the diff and the goal without the author's conversation or reasoning, and record its result on the PR. Fix its findings and have the fixes reviewed. Once the review leaves no open findings and CI is green on that commit, the author may add the PR to the [merge queue](docs/contributing/merging.md#landing-through-the-queue). The review bot is an optional extra reviewer. For these PRs this replaces the independent Code Review and merge actor steps in the org rules, [Review and merge](docs/contributing/merging.md#review-and-merge) and the review skills. Initiative proposals keep [their own merge rule](#program-bookkeeping).

The exception grants no other permissions. Verified identities, scope limits, holds, freeze windows, required CI, UX acceptance, architecture approvals and release authority remain unchanged. The org rules apply outside this exception.

## Repository intent

Serialization work follows the [pre-stable regeneration and first-stable freeze rule](docs/serialization.md#json-rules): regenerate changed fixtures now; change frozen formats and hashes only through an explicit decision after Elsa 4's first stable release.

`elsa-foundation` is the transitional Elsa foundation workspace. It contains the main Elsa domain core libraries, default foundation implementations, feature specifications, and architecture knowledge needed to guide the Elsa modular refactor.

The repo still supports feature development, but the operating model is shaped so feature-workspace assets can later move to a dedicated `elsa-workspace` repository.

## Feature delivery

1. **Agree on the outcome.** For substantial work, [plan on the GitHub issue](CONTRIBUTING.md#plan-feature-work). Describe the user scenarios, acceptance criteria and how to verify each one. Read linked plans and specs. Keep their requirements and approval gates. This workflow supersedes older generator commands.
2. **Check the design.** Apply both constitution gate indexes and the [review checklist](docs/contributing/review-checklist.md) before research and again after design. Record decisions and required approvals. Resolve findings and review the plan against the criteria before coding.
3. **Implement in testable steps.** Identify affected paths and tests, verify each change and keep the issue current. Link a separate design or spec when useful or required. A small fix can go straight to a PR with the applicable requirements, tests and review.
4. **Show the results.** Link the issue from the PR when one exists. Report evidence for each criterion, including failures and checks that did not run. Follow [Studio UX acceptance](#studio-delivery-acceptance) for visible changes and the applicable [review and merge rules](#program-bookkeeping). Verify the target branch after merge. If the PR targets another branch, also verify `main` when the work lands there.

**Proceed autonomously** once ownership and scope are clear and required approvals are in place. Choose implementation details, run tests and address review findings within that scope without asking again.

**Get human approval** from the owner for unresolved product decisions or changes to the agreed scope or acceptance criteria. For [initiatives](docs/contributing/initiatives.md), required architecture decisions and exceptions, follow the applicable approval process and wait for the designated approvers. Record the decision on the issue or link it there. Pause only the affected work. Existing holds, freezes and release authority still apply.

## Current focus

For 4.0, protect persistence, restart, recovery, cancellation, concurrency, replay and isolation. Follow [ADR 0101](docs/adr/0101-unobtrusive-activities-on-the-kernel.md) for activity work. Prefer small, verifiable changes that reuse existing code and fixtures. Preserve distinct failure coverage and support performance claims with measurements.

[ADR 0080](docs/adr/0080-elsa-4-simplification-decisions.md) sets the current direction: risk-based tests, internal-by-default types, Balanced persistence by default, pre-GA cleanup, plain-language renames and a smaller meta footprint. The owner's 11 October amendment makes Foundation/Studio consolidation the first priority and reactivates Foundation-owned GitBook documentation in parallel; see [program goals](docs/program-goals/README.md). Work that contradicts an ADR 0080 decision needs the owner's explicit go-ahead.

## Source-of-truth layers

Use the narrowest source that answers the task.

| Need | Canonical home |
|---|---|
| Quality gates, invariants, allowed exceptions, ratification | `.specify/memory/constitution-framework.md` and `.specify/memory/constitution.md` |
| Domain and architecture terms | `docs/glossary/` |
| Task workflows and skill descriptions | `docs/skills/catalog.md` |
| Work selection and handoff | [Agent protocol](#agent-protocol) and [concurrent work](#concurrent-work-claims) |
| Branches, PRs, review and merge | [Agent protocol](#agent-protocol) for GA delivery; otherwise [org AGENTS.md][org-agents] and [repo gates](docs/contributing/merging.md) |
| Repo contributor notes: PR gate evidence, generated maps, task paths, review checklist | `docs/contributing/` |
| Personal workflow/model preferences | `.agent-prefs/` for local selections; `docs/reference/` for committed catalogs/templates |
| Shared backlog, program-goal bucket registry, stewardship, active objectives, roadmap notes | `docs/program-goals/` |
| Human-led planning: initiatives, their coordinator and approvers, ADR agreement, the initiative branch and its pre-merge gate, the initiative board | `docs/contributing/initiatives.md` |
| Repo navigation, extension points, dependency/test maps | [docs/maps/README.md](docs/maps/README.md) (the generated maps are published on the [`generated-maps` branch](https://github.com/elsa-workflows/elsa-foundation/tree/generated-maps/docs/maps)) and `EXTENSION_POINTS.md` |
| Current gaps, draft decisions and findings | GitHub issues |
| Feature/work-unit specifications | `specs/` ([lifecycle and numbering](docs/reference/spec-lifecycle.md)) |
| AI-provider-specific adapters | `.claude/` and provider shim files |

Do not duplicate concept explanations in new docs. Link to the canonical glossary entry or map instead.

## Program goals and drift guard

`docs/program-goals/` is the shared backlog and planner for durable work. Use a named program-goal bucket when work belongs to one, and `none/free-flow` when the user is exploring, developing, researching or planning without one. Apply the drift guard quietly unless one of its triggers is present; the triggers and questions are in [Program goals and drift guard](docs/contributing/program-goals-and-drift-guard.md).

## Concurrent work claims

For GA delivery:

1. Reconcile previous assignments against current `main`, issue comments, open PRs and merged work. Resume eligible work you still own first. A worker label, an old session or a usage reset does not reverse a handoff. Leave parked, deferred and held work alone.
2. For new work, choose an eligible unowned issue in coordinator priority order. Respect existing assignments, claims and reservations. State your intended scope once on the issue using your verified GitHub identity, then recheck for overlap before editing. If ownership is unclear, ask the coordinator on the issue and move to other eligible work.
3. Continue your own branch and PR. Take over another worker's branch only after an agreed handoff, without opening a competing PR. For new branches use `agent/<worker>/<issue>-<slug>`. Recheck ownership and open PRs before committing. Prioritize finishing active work and limit parallel changes to what you can review and verify.

Outside GA delivery, follow [Issue Bus Lite][org-agents-ibl] and the [cross-harness protocol](https://github.com/elsa-workflows/.github/blob/973da9e57dacfef46249122ca99748bfd3c5e8b1/coordination/PROTOCOL.md) within the existing approved scope. Do not activate new workers or routines without owner approval.

## Branch and issue hygiene

Follow [Repository hygiene](docs/contributing/repository-hygiene.md). In short:

- Push a branch only when opening its PR (draft is fine) in the same session; otherwise keep the work local.
- Never restore a branch deleted on merge; its work is in `main`. Restore a swept branch from its `archive/` tag only when a maintainer asks to resume that work, and open its PR in the same session.
- File new issues as `needs-triage` only. The one exception is the [UX QA routine](docs/skills/catalog.md#ux-qa-routine), which files reproduced defects as `ready-for-agent`. Put checkpoints, receipts and evidence on the PR or the issue being worked, never in a new issue.
- Respect the program and issue limits in [Repository hygiene](docs/contributing/repository-hygiene.md#issues): active programs are exactly the Active rows of the [program-goal registry](docs/program-goals/README.md#registry), each authorized by an owner amendment in [ADR 0080 D0](docs/adr/0080-elsa-4-simplification-decisions.md#d0--focus), and there are at most 20 `ready-for-agent` issues. Each authorization applies only to its named scope. At the cap, extend the existing parent instead of filing more.
- Before closing an issue as not planned, run `git log origin/main -E --grep '(^|[^[:alnum:]_./-])#<number>([^0-9]|$)'`. If its work landed, close it as completed and name the commit or PR.

## Builds on a shared machine

Parallel sessions on one machine compete for the same CPU. Four concurrent solution builds on an 8-core machine have pushed the load average past 400, which makes every build slower and makes timeout-based tests fail when nothing is wrong.

- Build and test only the projects your change touches. Run a whole-solution test run only when the change is cross-cutting, and leave the rest to CI.
- A machine may queue `dotnet` build, test, restore, pack, publish, msbuild and clean commands through a build-slot wrapper earlier on `PATH`. When a command prints `[dotnet-build-slots] waiting for a build slot`, it is queued behind another session, not hung. Do not bypass the queue, and allow for the wait in command timeouts.
- Check `uptime` before trusting a timing-shaped failure. The load average counts runnable tasks, so compare it with the core count, and rerun at lower load before calling the failure real.
- A process started as a background job of a non-interactive shell ignores SIGINT. Stop such a process with SIGTERM; a SIGINT that has no effect there does not mean the process hangs on Ctrl+C.

## Studio delivery acceptance

Design around the user's task and observable outcome, not the domain model, API endpoints, CRUD operations or module boundaries. Before nontrivial UI work, establish the user journey, decision-critical information, primary actions and recovery states; use progressive disclosure and sketch meaningful interaction changes before implementation. Follow the task-first design and evidence requirements below; do not confuse functional correctness with usable interaction.

For visible UI or interaction changes, follow [Studio UX acceptance](docs/contributing/studio-ux-acceptance.md): define the user goal/reference/states before coding, verify the composed host, retain current-commit downloadable visual evidence, and include independent UX acceptance in the existing review loop. A green test summary without inspected experience is incomplete acceptance. Keep failed/not-run states visible and fix/retest before claiming the feature done.

## Program bookkeeping

For GA work, record material progress, blockers, decisions, handoffs and completion on the existing issue or PR. Link the PR and verification evidence rather than repeating updates. Mark checks that failed or did not run. For other work, follow [program bookkeeping](docs/contributing/merging.md#program-bookkeeping).

Every PR carries this repo's gate evidence as a PR comment; that evidence is required for review, not permission to merge. GA PRs follow [Review and merge](#agent-protocol) above. Outside GA delivery, merging follows the [org review and merge rules][org-agents-review]: request review using the [canonical exact-head receipt](docs/contributing/merging.md#review-and-merge); registered independent Code Review approves, and the existing merge actor (`elsa-workflows-review-bot[bot]`) merges under the canonical gates and recorded exceptions. Reviewer registration alone grants no merge authority. An initiative proposal (a PR whose base is an `initiative/*` branch, or the branch of a proposal stacked on one) is the exception: the initiative's coordinator merges it after the [pre-merge gate](docs/contributing/initiatives.md#the-pre-merge-gate). See [PR evidence](docs/contributing/merging.md#pr-evidence).

## Post-merge gates

`CI` also runs on every push to `main` and nightly. Before starting work that assumes a healthy main, check for an open `main is red: CI` issue first; see [Post-merge gates](docs/contributing/merging.md#post-merge-gates).

## Refresh generated maps

The documentation maps are not committed to `main`. Generate them locally with `dotnet run --project tools/maps/Elsa.Maps.Generator -- all` (same paths, git-ignored), or read the set CI publishes after each merge: browse <https://github.com/elsa-workflows/elsa-foundation/tree/generated-maps/docs/maps>, fetch raw files from `https://raw.githubusercontent.com/elsa-workflows/elsa-foundation/generated-maps/docs/maps/<file>`, or run `git fetch origin generated-maps` and `git show origin/generated-maps:docs/maps/<file>`. The dependency-map dataset, `docs/maps/dependency-map.json`, is not committed either: the versioning calculator derives it from each commit's own tree (spec 259), and it is published with the maps. `-- check` guards the committed solution filters; commit them only when they change. See [Generated maps](docs/contributing/generated-maps.md).

## Personal operating preferences

Maintainers publish organization-repository branches and contributors use fork PRs; per-user selections live in ignored `.agent-prefs/`. See [Agent preferences](docs/contributing/agent-preferences.md).

## Task paths

| Task | Entry point |
|---|---|
| Feature development | [Feature delivery](docs/skills/catalog.md#feature-delivery) and [task path](docs/contributing/task-paths.md#feature-development) |
| Architecture development | [Critical Constitution Review](docs/skills/catalog.md#critical-constitution-review) or [Work Unit Planner](docs/skills/catalog.md#work-unit-planner) |
| Work on or linked to an issue of type Initiative | [Initiative Coordination](docs/skills/catalog.md#initiative-coordination) and [initiatives](docs/contributing/initiatives.md) |
| Codebase verification | [Verify Codebase Against Constitution](docs/skills/catalog.md#verify-codebase-against-constitution) |
| Backend e2e tests | [Backend e2e tests](docs/contributing/task-paths.md#backend-e2e-tests) and [e2e-tests/README.md](e2e-tests/README.md) |
| Constitution review of a change | [Review checklist](docs/contributing/review-checklist.md) |
| Glossary lookup | [docs/glossary/root.md](docs/glossary/root.md) and [docs/glossary/elsa.md](docs/glossary/elsa.md) |
| Feature composition | [Feature Composition Explorer](docs/skills/catalog.md#feature-composition-explorer) |
| Architecture tour | [docs/architecture-tour.md](docs/architecture-tour.md) |

## Constitution boundary

Both constitutions are ratified at the document level (2026-08-08; now framework v9.0.0 and Elsa v11.0.0); sections marked draft or provisional, framework §2.24 and Elsa §E2.8 activity versioning, Model X and §E2.9, are excluded from that ratification. Warn users when a section's draft or provisional status matters to their task, and route unratified material through [Constitution Readiness](docs/program-goals/constitution-readiness.md).

New work moves toward this rule: constitution for gates and governance, glossary for meanings, skills for executable workflows, maps and catalogs for navigation and generated facts, issues for current findings and unfinished work.

[org-agents]: https://github.com/elsa-workflows/.github/blob/main/AGENTS.md
[org-agents-ibl]: https://github.com/elsa-workflows/.github/blob/main/AGENTS.md#issue-bus-lite
[org-agents-review]: https://github.com/elsa-workflows/.github/blob/main/AGENTS.md#review-and-merge-rules
