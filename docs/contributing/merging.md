# Merging and post-merge gates

Moved from `AGENTS.md` (#2578). Claiming, PRs, review and merge follow the org-wide [Issue Bus Lite][org-agents-ibl] protocol, which wins over this page on conflict. This page adds the evidence a PR in this repository must carry. The [Merge Gate](../skills/catalog.md#merge-gate) is the executable checklist for that evidence.

## Program bookkeeping

When work belongs to a program, the GitHub issue is the public, legible record of progress.

- Comment on the issue at every state transition: the claim (`claim: <worker> starting`), the PR (`pr: <url>`), each review round and its outcome, and merged or closed. Post as the authorized agent App (Claude sessions as `elsa-workflows-claude[bot]`, Codex as `elsa-workflows-codex[bot]`). After v1 activation, use the canonical attribution envelope on receipts and review discussion; historical receipts retain their original validity. Owner-account fallback requires explicit scoped authorization and its required role tag and attribution; never use it for scheduled tasks.
- Throttle concurrent agent sessions on one program to two or three.

## PR evidence

Every PR carries this evidence. It is what a reviewer checks, not permission to merge.

- The PR body has `Fixes #<n>` and maps each acceptance criterion of the issue to its evidence.
- The build passes, and the affected suites pass as whole test projects. Run them with [`python tools/ci/local_tests.py`](#local-affected-tests), which selects what CI selects and reports each project's executed and listed test counts; a green summary reports only what ran.
- The architecture guard passes: run `bash tools/architecture/restore-ci-project-graph.sh`, then `dotnet test essentials/tests/Architecture/Tests/Elsa.Architecture.Tests.csproj`.
- The generated-maps check passes: `dotnet run --project tools/maps/Elsa.Maps.Generator -- check`, which compares the committed solution filters. The documentation maps and the dependency map are not committed, so no PR regenerates them. See [Generated maps](generated-maps.md).
- A PR whose every changed path is documentation, specs or agent files (`docs/**`, `specs/**`, `.specify/**`, `.agents/**`, `.claude/**`, `tools/initiatives/**` (standalone initiative gate scripts; the retired-persistence-family guard over `tools/` then runs only on a direct push to `main` and nightly), root `*.md` other than `EXTENSION_POINTS.md`) gets a fast `Build & test` and `Full tier`: the Python guards and the catalog link check, with no .NET build. Build and test inputs among those paths, such as `specs/*/contracts/**` and MSBuild or analyzer config files, still get the full run, as do pushes to `main` that did not come through the merge queue, the nightly schedule and manual runs.
- When a `ProjectReference` changed, `dotnet restore Elsa.Server.slnx --locked-mode` passes.
- A PR that finishes a spec sets its `**Status**:` to `Implemented` (or `Superseded`/`Abandoned`) in the same PR, per the [transition rule](../reference/spec-lifecycle.md#transition-rule). There is no follow-up status PR.
- A diff review is done, and a revert or mutation bite-proof shows red then green wherever a behavioral change is claimed.
- The evidence is posted as a PR comment, because that comment is the notification of record.

Visible Studio changes also carry the [UX acceptance receipt](studio-ux-acceptance.md#independent-ux-acceptance-review): exact head, goal/reference, actual states inspected, downloadable composed evidence, independent reviewer, findings/retest and unverified states. Machine proof success is separate from visual approval. Failed or incomplete UX acceptance is not delivery acceptance, including under a standing self-merge exception.

## CI tiers

CI runs in two tiers (spec 263). [`tools/ci/test-tiers.json`](../../tools/ci/test-tiers.json) assigns every test project to one of them and groups the projects into shards that run in parallel.

- **One gate: the PR tier, on every commit.** The required check `Build & test` (workflow `CI`) is the aggregate of `Plan tiers`, the `PR shard (n)` jobs, `Architecture guards`, `Core-only build & test` and, on a pull request, `Generated maps`, plus `Studio frontend lint, typecheck & unit tests` when the change touches Studio. The Studio frontend and generated-maps results are checked before the documentation-only fast path. Each shard runs its assigned projects or class groups on its own runner. See the full solution build rule below. This is the lean CI (owner-approved 20 Nov 2026): one gate of about 12 minutes on pull requests and pushes to `main`.
- **Full tier, nightly.** The integration-tier projects and every EF container suite with its required-provider mode, plus the Secrets EF composition proof, run in `CI`'s nightly schedule (02:41 UTC) and on a manual run, not on pull requests or pushes. Run the full tier on a branch, a draft's head included, with `gh workflow run ci.yml --ref <branch> -f tier=full`; do that before merging a change to a store or another container-backed path (K1b store work included), and say so in the PR's evidence.
- **The other heavy suites, nightly.** The Studio browser shards, the composed Studio UX acceptance, `Studio .NET build & test`, the Ubuntu/Windows backend source journeys, the pinned published-image pair and the shuffled Workflows unit tests also run only in the nightly schedule and on a manual run that selects them (see below).
- **One issue per red nightly suite.** `Alert on a red main` files or updates `main is red: CI` when the gate fails on a push or the nightly run, and `main is red: CI nightly, <suite>` for each heavy suite that fails in the nightly run. Elsa 4 Lead triages them each morning.
- **Two stub checks until the ruleset changes.** `Full tier` and `Generated maps fresh` are still required by ruleset `main-2`, so `CI` keeps both as pass-through jobs that report success on every pull request. The real generated-maps check runs as `Generated maps` inside `Build & test`. Once an admin drops the two contexts from `main-2`, the stubs are deleted. The `full-tier` label and the `CI_FULL_TIER_EVERY_PUSH` variable no longer change anything.
- **Merge queue** ([#3786](https://github.com/elsa-workflows/elsa-foundation/issues/3786), owner-approved 24 Dec 2026). An approved PR lands through GitHub's merge queue once `main`'s ruleset has the merge queue rule. The queue merges the PR onto `main` plus the entries ahead of it, and `CI` runs the whole PR tier, with no affected-test narrowing, on that exact commit (`merge_group` event). `Build & test` must be green there before the entry lands. Several entries are tested at once, so PRs no longer wait for each other's CI. A failed or conflicting entry is removed from the queue and `main` is untouched. See [Landing through the queue](#landing-through-the-queue).
- **Kernel prototype gate.** `Kernel prototype gate` (workflow `CI`, not a required check) runs the standalone kernel model's gate on a PR, draft or ready, that changes `prototypes/kernel-model/**`, `tools/ci/kernel_prototype_gate.py` or `.github/workflows/ci.yml`, and reports as skipped on any other PR. The `Kernel prototype nightly` jobs run in `CI`'s nightly schedule. Run either on a branch with `gh workflow run ci.yml --ref <branch> -f suite=kernel-gate` (or `suite=kernel-nightly`).
- **ETL worker recovery** ([#6604](https://github.com/elsa-workflows/elsa-foundation/issues/6604)). This owner-approved exception changes the cadence of six methods in ordinary PR validation. The project keeps its single PR-tier assignment under [constitution §E7](../../.specify/memory/constitution.md#e7-ci-test-tiers) and [spec 263 FR-018](../../specs/263-tiered-ci/spec.md). When both sides of a PR have the audited `extensions/Etl` tree, the ETL project still builds and runs. Six named worker methods (12 cases) are deferred: five HTTP durability boundaries, error-route retry, source retry-after, two lost-response cases, two cursor restart points and repeated worker kills. All other tests in that project still run, including credential rotation, endpoint policy and the native publication reader. A change to the ETL tree restores the full run wherever that project is selected. Pushes to main, nightly CI and manual PR-tier qualification run the whole assembly. To qualify a checkout directly, run `dotnet test extensions/Etl/tests/Tests/Elsa.Etl.Tests.csproj -c Release -p:RestoreLockedMode=true`. When the ETL owner resumes the milestone, ETL enters a supported profile, or a deferred case becomes a witness for supported behavior, restore the relevant methods in `tools/ci/test_tiers.py`, update the independently pinned expectations in `tools/ci/test_run_shard_retry_policy.py` and this inventory, and verify the restored identities in the PR TRX. To restore every case, remove the ETL deferral from the planner and its dedicated regression test.
- **Only the affected shards, on a pull request** (#3787). On a `pull_request` run, the PR tier keeps only the shard units and split groups whose test project the PR's changes can reach, and drops a shard left empty. [`tools/ci/affected_tests.py`](../../tools/ci/affected_tests.py) decides, from the PR's diff against today's `main`. A test project is affected when it, or a project it references through `ProjectReference`, owns a changed path. A path belongs to every project whose directory encloses it, and to every project that reads it from outside: an MSBuild `Import`, a linked `Compile`, a `None` item copied to the output, a path property, or a repository path the test's C# builds with `Path.Combine`, such as evidence under `specs/`, Studio fixtures or a sibling app. `Plan tiers` lists in its run summary the changed projects, the selected test projects, and the reason when everything runs.
  - **Everything runs** when the PR changes a shared build input: `Directory.*.props`/`.targets`, `Directory.Packages.props`, `global.json`, `NuGet.config`, `.editorconfig`, a `.sln`/`.slnx`, a file a `Directory.*` file imports, or a project it adds to every project (the analyzers). It also runs everything for a change under `.github/**`, `tools/ci/**`, `tools/maps/**`, `tools/architecture/**` or `tools/solution-filters/**`, for `tools/bpmn/restore_evidence.py`, for a `packages.lock.json` outside a project, for a deleted project, for any other path outside every project that is not documentation, and whenever the diff or the project graph cannot be read.
  - **No shard of their own.** Markdown outside a project, or not named by its csproj, a spec contract (`specs/*/contracts/**`) and a solution filter (`.slnf`) are read only by Architecture guards, Core-only, `Generated maps` and the Python guards in `Plan tiers`, which run on every PR that is not documentation-only. The `studio/` tree and the `tools/studio/` probes have their own jobs. A test that reads one of these paths is still selected.
  - **Building the solution.** When a PR selects shards, at least one builds the whole solution, which catches compile breaks anywhere in the solution (#543). Other runners may build a temporary solution filter for their selected whole projects and MSBuild dependencies. A shard qualifies only when its selected roots match its `qualifiedBuildRootsSha256` in `tools/ci/test-tiers.json` (SHA-256 of sorted project paths, one per line, including the final newline). Qualify a changed root set against full-build discovery, results and fixture outputs before updating its digest. Split groups and unmatched sets use the full build. Push, merge-group, nightly and dispatch builds keep their existing paths. When a PR keeps no PR shard but changes a solution project that neither Architecture guards nor Core-only builds, one PR shard still runs, cut to its quickest project.
  - **Nothing affected still reports.** `Build & test` passes on an explicit `pr_count` of 0 once Architecture guards, Core-only and Generated maps pass. `Generated maps` always runs on a pull request.
  - **The trade-off.** A dependency the selection cannot see, such as a test that builds a path from variables, is missed on the PR. Pushes to `main`, the nightly run and manual runs run every shard; the push run on `main` is where such a miss shows up.
- **CI starts by itself only for `main`** (spec 1251): pull requests to it, its merge queue and pushes on it. A pull request to an initiative branch (`initiative/*`, see [Initiatives](initiatives.md)) starts no CI. Its test evidence is the summary of [`python tools/ci/local_tests.py`](#local-affected-tests), posted in its evidence comment. The coordinator starts CI on the initiative branch by hand, with `gh workflow run ci.yml --ref initiative/<n>-<slug> -f tier=full`, at each sync and before the branch lands; the landing PR to `main` runs every required check as any PR to `main` does. `test_tiers.py check-workflows` keeps the pull-request target at exactly `main`.
- **The tier rule.** A test project that reaches Testcontainers, directly or through a referenced test project, is integration tier. So is one that launches a child host (a Workbench host, a child host process, a worker, a probe or the `dotnet-elsa` CLI) and takes 2 minutes or more. Every other project is PR tier. A new test project needs an entry in the manifest; `Generated maps` (and so `Build & test`) fails until it has one. Check locally with `dotnet run --project tools/maps/Elsa.Maps.Generator -- test-tiers-check`.

The heavy source proofs run as jobs in `CI`'s nightly schedule: Studio browser/.NET validation and the composed
Studio UX suite, the Ubuntu/Windows backend source journeys, the pinned published-image
pair and the Workflows unit-order checks. Pull requests and pushes to `main` run the Studio frontend checks when
Studio changed (`tools/ci/workflow-paths.json` keeps that path scope), not the heavy proofs. Task-specific local UX
acceptance remains part of each visible change’s review. Run an individual suite on a branch before merging when a
change needs its proof, without starting the backend tiers:

```bash
gh workflow run ci.yml --ref <branch> -f suite=studio
```

Other suite values are `backend-source`, `published-images`, and `studio-order`.
The manual `weaver` value replays the [classic Weaver package witness](../../tools/studio/Weaver.Conformance.Probe/README.md)
from its pinned source.
The default `suite=ci` retains the existing `tier=full|pr` dispatch. Marking a PR ready starts no run:
the draft's last run covers the same commit with the same jobs, and a second suite would make GitHub wait for the required
checks again (#3708). A later push starts a new run and supersedes one in progress.

Trusted flake recording, CodeQL scanning, daily stale processing and the weekly branch sweep share the
`Repository maintenance` workflow. Flake artifacts remain data read by default-branch code with
a separate issue-write token; ordinary PR jobs still have read-only tokens.

**The draft rule.** A PR stays a draft until its own review is done.

1. Open it as a draft, and push and fix freely.
2. Run the review loop, [Auto-Review Loop Then Merge](../skills/catalog.md#auto-review-loop-then-merge), on the draft until a round leaves no surviving findings. If it reaches its cap unconverged, go on to step 3 anyway and list the findings still open in the evidence comment: Code Review never reviews a draft.
3. Only then mark it ready and request review:

   ```bash
   gh pr ready <n>
   ```

**Why review the draft.** Code Review is the independent final check of a PR its author is already confident in, not its first reviewer, and a draft push is the cheap place to find and fix problems:

- **Every push**, draft or ready, runs the PR tier, about 13 minutes and about 45 job-minutes when every shard is affected. Only a PR whose whole diff is documentation takes the fast path.
- **The heavy suites** (the full tier, the Studio Chromium shards, Studio .NET and composed UX) do not run on a PR. Dispatch the ones a change needs on its branch (see above). Accepted gap: a regression they would catch shows up in the next nightly run, up to a day after merge, and files its own issue.

So fix rounds belong on the draft. A finding from Code Review is still fixed on the ready PR, but the local rounds should leave few.


<a id="landing-through-the-queue"></a>**Landing through the queue.** Once the merge queue rule is on, being behind `main` does not block a merge, and nobody merges `main` in just to catch up: the queue tests the combined result. Until then, merge `main` in before a PR lands.

- **When to merge `main` in.** Only for a conflict, or when the queue removed the PR because it fails together with what landed. Fix it on the branch and request review of the new head.
- **How the merge actor lands a PR.** After approval and a green `Build & test` on the exact head, it adds the PR to the queue, pinned to the approved commit. The older `PUT .../merge` endpoint does not support a merge queue.

  ```bash
  gh api -X PUT repos/elsa-workflows/elsa-foundation/pulls/<n>/merge-async -f sha=<approved head> -f merge_action=merge_queue
  ```

  The response means the PR is queued, not merged. Report it as merged only once GitHub does.
- **Standing self-merges use the queue too.** Some accounts can bypass `main`'s ruleset. Never set `bypass_rules`, `merge_action=direct_merge` or `gh pr merge --admin`: a direct merge skips the combined test and makes every queued entry rebuild.

**The full tier on a branch.** Start `CI` by hand on the branch, a draft's included:

```bash
gh workflow run ci.yml --ref <branch> -f tier=full
```

It runs both tiers, the EF container suites included, and reports in the Actions run, not under the required `Full tier` check (a stub until `main-2` drops it). There is no label for it. `-f tier=pr` runs the PR tier only.

**Retries and quarantine.**

- **One retry.** A failing test is re-run once, in both tiers. A test that passes on its retry does not fail the run: the run summary lists it, and the [CI flake tracker](https://github.com/elsa-workflows/elsa-foundation/issues/6987) records it.
- **Quarantine.** A known flaky test can be quarantined. Add an entry to `quarantine` in the manifest, naming the test's fully qualified method name and its open tracking issue. A quarantined test still runs; its failure is reported with the issue link and does not fail the run.
- **Tracking issues.** A PR that adds or changes an entry fails when its issue is missing or closed. `main` and the nightly run check every entry, so closing an issue without removing its entry files `main is red: CI`. Fix the test, then remove the entry and close the issue in the same PR.

**Slow tests.** A PR-tier test that takes more than 10 seconds is reported in its shard's summary. That is a report, not a failure, until the owner switches it on (spec 263, FR-020).

## Local affected tests

Run the tests your changes can affect with one command, from any worktree (spec 1251):

```text
python tools/ci/local_tests.py
```

[`tools/ci/local_tests.py`](../../tools/ci/local_tests.py) uses CI's own selection ([`tools/ci/affected_tests.py`](../../tools/ci/affected_tests.py), see [CI tiers](#ci-tiers)), so a local run and `Plan tiers` agree on what a change reaches. Use it for the "affected suites" of the [PR evidence](#pr-evidence) and of the review loop, and paste its summary into the evidence comment.

- **What counts as changed.** Everything between the merge base with the PR base and your working tree: committed, staged, unstaged and untracked files. The base is the open PR's base branch, else `origin/main`; `--base <ref>` overrides it, and a stacked PR needs no flag.
- **PR tier by default.** It runs the affected PR-tier test projects as whole projects and lists the affected integration-tier projects as skipped. `--tier full` runs those too. A container suite runs only when a container runtime is reachable; the Secrets composition suite stays with CI.
- **"Everything" asks first.** A change to a shared build input, or to CI tooling, selects every test project. The command then stops and asks for `--all`. A documentation-only change selects nothing.
- **Look before you run.** `--select-only` prints the selection and the reason, and builds nothing. `--only <text>` runs just the selected projects whose name contains the text and lists the others as affected and not run; use it while iterating, and run without it for the evidence. `--filter "<expression>"`, together with `--only`, passes the expression to `dotnet test --filter` (and to its `--list-tests`) for those projects, to rerun a few named tests or one class at a time through the same slots, `--no-build` and timeouts; for example `--only Elsa3.Activities.Design.Import.Integration --filter "FullyQualifiedName~DispatchWorkflowCallTests"`. A filter that matches no test in a project fails that project, the summary names the filter, and a filtered run is not whole-project evidence. It does not apply to Studio packages, so the run is refused while `--only` still keeps one.
- **One build, then tests.** It restores in locked mode, builds the selected projects once, and runs each test project with `--no-build`. The restore covers every affected server project, also the integration-tier ones it does not run and also when no test project is left to run, so a stale lock file there is found here and not in CI. `--no-fetch` skips fetching the base first.
- **Sessions queue.** Building holds a machine-wide build slot, so a second session waits and says whose build it waits for, instead of building beside it. Test runs take one of two machine-wide test slots. Set `ELSA_LOCAL_TESTS_BUILD_SLOTS`, `ELSA_LOCAL_TESTS_TEST_SLOTS` or `ELSA_LOCAL_TESTS_BUILD_WORKERS` to change the limits. A slot whose holder died is reclaimed once the build or test it started has ended too.
- **Hangs are bounded.** A test that makes no progress for 10 minutes is stopped and named, as in CI. A test project that runs longer than 15 minutes is stopped and reported as failed, with the last test it printed; `localRun` in [`tools/ci/test-tiers.json`](../../tools/ci/test-tiers.json) raises that for the projects that need more.
- **Lock files stay as they are.** A locked restore never rewrites a `packages.lock.json`. When your change does alter a `ProjectReference` or a package version, the command stops and names the projects whose lock files are stale. Run `python tools/ci/local_tests.py --update-locks` to regenerate exactly those, commit the lock files that changed, and run the command again.
- **The summary.** It lists the base, the selection reason, each project's executed and listed test counts, its duration, and the projects it skipped. A project that ran fewer tests than it lists fails the run; when its tests could not be listed, the row says the count is unchecked. An affected test project that the manifest does not name fails the run, as it does in CI. A failing test on the quarantine list is reported and does not fail the run. Logs and TRX files are under `artifacts/local-tests/`.
- **Exit codes.** `0` passed or nothing to run, `1` a failure, `2` the run was refused (no base, "everything" without `--all`, stale lock files, a results directory that is not empty, `--filter` without `--only` or with a Studio package left to run), `130` the run was interrupted and its build or test stopped.

- **Studio packages.** A change in a Studio workspace package (`studio/pnpm-workspace.yaml`, the extensions' `Client` packages included) also runs `pnpm --filter <package> test` for that package and for every workspace package that depends on it. A shared file in the Studio root, such as `tsconfig.base.json` or `pnpm-lock.yaml`, selects every package. Dependencies are installed with `pnpm install --frozen-lockfile`, through `corepack` when pnpm is not on the path. Studio's browser tests and .NET tests are not run here.

## Review and merge

These steps restate [Issue Bus Lite][org-agents-review] for convenience; the org file governs.

- An author never reviews, approves or merges its own PR, or one it committed to.
- Request review only once the PR is ready and its own review loop has ended on the draft: converged, or capped with open findings listed in the evidence comment ([the draft rule](#ci-tiers)). Use the canonical exact-head review-request receipt (with attribution after v1 activation). A verified available legacy router is optional; do not ping paused or unavailable agents. Any registered authorized independent Code Review role holder in scope can pick up the request under the canonical rules. Other automated tools and spec/standards reviews remain advisory; named architecture, initiative and UX gates remain required.
- Review is a loop. Fix actionable findings in new commits, without force-pushing, and reply `Fixed in <sha>` or `Won't fix: <reason>` on each thread; request independent review on the new exact head. When the independent review leaves no actionable findings and every required check (`Build & test`, plus the `Generated maps fresh` and `Full tier` stubs while `main-2` still requires them) is green on the exact head commit, the incumbent merge actor (`elsa-workflows-review-bot[bot]`) may merge after checking all gates, [through the queue](#landing-through-the-queue) once it is on. Reviewer-only principals do not merge. New commits after approval need fresh approval.
- After 6 rounds with blocking findings left, comment `blocked: review loop exhausted` and add `needs:decision`; that escalates to Sipke.
- Owner exception: an explicit instruction from Sipke in an agent session counts for that one action only. Record it in the PR, for example `merged on Sipke's instruction`.
- Fallback: if no eligible independent reviewer or merge actor is available, preserve the pending exact-head request; the canonical standing self-merge, outage and explicit owner exceptions remain unchanged. Sipke may approve and merge manually under the existing rules.
- An ADR or spec approval/amendment PR in an initiative's scope follows the
  [initiative boundary and scope rules](initiatives.md#two-planning-systems-and-one-way-of-working), including PRs
  linked through descendant issues or issues they close; a missing link does not exempt a topic on the board. It
  stays a draft until the [agreement rule](initiatives.md#how-work-flows) is met on its final text and approval plan:
  every designated human non-author approver has approved the current head, or an earlier commit whose approval
  remains valid under that rule's materiality threshold, and any designated human author has recorded agreement
  without self-approving. Bot review never counts as architectural agreement, and a manual merge follows the same
  rule. Material changes and changed approval plans require fresh agreement; non-semantic edits retain it. The
  coordinator records the compared commits and explains exactly what changed and how it affects each reviewer's prior
  answers when requesting renewed agreement. Such a PR normally targets the initiative branch and is merged as the
  next bullet says. Whenever it targets `main` instead (its initiative has landed, it has not been retargeted yet, or
  its author works outside the board), Code Review does not approve or merge it before agreement, and this rule does
  not relax the normal Code Review approval and CI requirements on the exact head. A delivery PR that only advances an already agreed spec's lifecycle status follows
  the normal merge path without reopening its architectural agreement.
- **Initiative branches.** A PR whose base is an `initiative/*` branch, or the branch of a proposal PR stacked on one,
  is an initiative proposal. It carries no required CI checks and starts no CI (see [CI tiers](#ci-tiers)); an implementation PR's test
  evidence is its [local affected-tests](#local-affected-tests) summary. Code Review does not merge it, and the initiative's
  coordinator merges it after the agreement rule and the [pre-merge gate](initiatives.md#the-pre-merge-gate) (a
  stacked child is merged into its parent by the parent's author), per the
  [org review and merge rules][org-agents-review]. Its author runs the review loop on the draft as usual, posts the
  evidence and requests the approvers instead of Code Review; it stays a draft until agreement. The landing PR from an
  initiative branch to `main` follows the normal path on this page, and registered independent Code Review approves it and the existing merge actor merges it. Its
  decisions are already agreed, so one approver's attestation comment stands in for the per-PR agreement rule
  ([Landing](initiatives.md#landing)).
- When a stop condition in the org file applies, follow the canonical blocked and exact-reference release procedure: identify the reason, add `blocked` (or `needs:decision` for a missing decision), remove readiness and release only your own specific claim by URL. Remove only your own existing user assignment, if any. Do not release claims merely for routine waiting or an owner stand-down; follow the canonical checkpoint/hold instructions. Red checks on the base branch count only when they are required checks.

## Post-merge gates

Main CI finishes the active push run and retains the newest pending push in its branch concurrency group. Intermediate pending commits are replaced. This gives continuous merges a completed validation result while bounding the queue to one active and one pending run. Pull-request updates continue to cancel their superseded head. Focused proofs diff the surviving push from the head of the last push run that ran (#4713), so a replaced pending Studio push still selects its Studio frontend checks in the next run; the browser proofs run nightly. A manual `gh workflow run ci.yml --ref <committed-ref> -f suite=studio` supplies the full Studio proof for a specific head when needed. The nightly composed suite and task-specific local acceptance retain their own coverage.

A green PR is not the end of the gate. A push whose commit already passed `Build & test` in the merge queue does not build and test it again; `Plan tiers` says so in its summary. Every other push, a direct merge included, gets the full gate. `CI` runs on every push to `main` as well as on pull requests, because a required check can be bypassed and because a change that passes on a branch can still break main in combination with what landed beside it, and the push run catches that. The push run is the gate only (and the Studio frontend checks when Studio changed since the last push run that ran, so a merge whose own run was replaced while pending, or whose head carried `[skip ci]`, still reaches them, #4713): the integration shards, the EF container suites and the other heavy suites run in the nightly run, not on pushes to `main`. Its `Generated maps` job, which checks the committed solution filters and runs the generator self-tests, runs on pull requests, pushes and the nightly run. The same push run publishes the documentation maps to the `generated-maps` branch; see [Generated maps](generated-maps.md). The EF container suites (every Testcontainers test project, each run whole with its required-provider mode armed where it has one, plus the Secrets EF composition proof) run in the [full tier](#ci-tiers): in `CI`'s nightly schedule and on manual dispatch, not on pull requests or pushes to `main`. The former `HTTP workflow performance` gate was retired with all performance measurement by owner decision (#1668, ADR 0073); no performance workflow remains to run or to report as passed. Deterministic EF command-count budgets per reference workflow are correctness gates, not performance measurement, and are allowed (ADR 0080 D2).

When `CI` fails against `main` or on its nightly schedule, it files or updates a GitHub issue titled `main is red: CI`. The separate `Integration (nightly)` workflow and its `main is red: Integration (nightly)` issue are gone; `CI`'s nightly run took over its projects (#2632). Those issues are machine-filed, deduplicated by title, and never auto-closed:

- Treat one as a live report that main is failing that gate right now, not as stale noise.
- Fix forward or revert; nothing can be blocked after the fact, since the commit has landed.
- Close it by hand once the gate is green and the cause is understood. A later green run leaves it open on purpose.

Check for one before starting work that assumes a healthy main; it explains a local failure you would otherwise spend the session chasing.

[org-agents-ibl]: https://github.com/elsa-workflows/.github/blob/main/AGENTS.md#issue-bus-lite
[org-agents-review]: https://github.com/elsa-workflows/.github/blob/main/AGENTS.md#review-and-merge-rules
