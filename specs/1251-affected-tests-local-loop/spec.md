# Feature Specification: Affected tests for local review loops

**Feature Branch**: `agent/claude/1251-affected-tests-local-loop`

**Created**: 2026-12-02

**Status**: Implemented — PR #6425, 2026-12-02; see [Evidence](#evidence) for what was and was not measured

**Input**: Joey Barten: a spec around the dotnet-affected tool, so that agents' local review loops (and CI) run only the tests a change affects. Background: sessions on the Elsa 3 converter run test suites for hours, several sessions build the same projects at the same time on one machine and collide, and builds regenerate `packages.lock.json` files the change did not touch.

## The problem, with an example

PR #6409 changed one production file, `extensions/Elsa3/src/Mapping/Services/Elsa3ExpressionRewriter.cs`, and three test files in `Elsa3.Mapping.Tests`. It merged on 2026-12-02.

- **No one tool says what "affected" means locally.** Step 5 of `elsa-auto-review-merge` says "re-run affected suites as whole projects", and `docs/skills/catalog.md` says the same, but neither names a tool. Each session therefore picks the test projects itself.
- **The change reaches 18 test projects.** `tools/ci/affected_tests.py` counts 18 test projects behind that one file, because `apps/Elsa.Workbench.Host` references `Elsa3.Mapping`.
  - Eight are in the PR tier: Elsa3 Mapping, Elsa3 Migration, Elsa3 Import Integration, Elsa3 Import EF, Architecture, Architecture Analyzers, Modularity and Versioning Calculator.
  - Ten are in the integration tier. They include `Elsa.Workbench.Tests` (about 30 min in CI), `Elsa.Cluster.EntityFrameworkCore.Tests` (about 16 min) and `Elsa.Cli.Tests` (about 6 min). One of the ten is a container suite.
- **The same project runs for minutes or for hours.** Session transcripts from 2026-12-02 report `Elsa3.Activities.Design.Import.Integration.Tests` at 1 m 37 s, 2 m 25 s, 8 m 32 s and 2 h 20 m. One run of it, in a sibling worktree, started at 13:07 and was still running at 15:35. `Elsa3.Mapping.Tests` took 1 s to 34 s.
  - The spread comes from the machine, not from the test count. Each `dotnet test` starts about 20 MSBuild worker nodes, one per core. Three concurrent sessions had about 60 alive at once.
  - Nothing bounds a hung test host, because no run passes a hang timeout.
- **Local runs rewrite unrelated lock files.** `Directory.Packages.props` turns on `RestorePackagesWithLockFile` for 515 lock files across 557 projects. CI restores with `--locked-mode`; a local build does not, so a restore that resolves differently rewrites lock files the change did not touch.
- **CI gives initiative PRs no test signal today.** Every recent CI run on an `initiative/3052` PR ends in about a minute, for two reasons:
  - `Plan tiers` rejects an evidence file over its 2 MiB cap (`specs/1207-json-data-integrity-baseline/evidence/fixtures/etl/current-v1/published/workflow.db`, 2,400,256 bytes).
  - `Generated maps` fails.

  The local run is therefore the only test evidence those PRs get. That failure is tracked separately; this spec does not fix it.

## Decision: extend the repository's selector, do not adopt dotnet-affected

The repository already computes affected test projects. Spec 263's `Plan tiers` job calls `tools/ci/affected_tests.py` (issue #3787, PR #3791, extended in #4373 and #4631) on every pull request. The two tools compare as follows.

| Question | `tools/ci/affected_tests.py` (in repo) | dotnet-affected v7.0.1 |
|---|---|---|
| Project references | Reverse closure over `ProjectReference` | MSBuild `ProjectGraph` |
| Files outside a project's folder | MSBuild `Import`, linked `Compile`, copied `None`/`Content`, path properties | Any evaluated MSBuild item or import (Microsoft.Build.Prediction) |
| Inputs a test reads at run time (`Path.Combine` to `specs/*/evidence`, Studio fixtures) | Yes, it scans the C# under `tests/` | No. A file that no MSBuild item names belongs to no project. |
| Shared inputs (`Directory.*`, `global.json`, CI tooling) | Selects everything | Projects that import them |
| `Directory.Packages.props` | Selects everything | Per changed package; transitive pins missed (#202) |
| Knows the PR and integration tiers | Reads `tools/ci/test-tiers.json` | No |
| Runtime and install | Python, already in CI; about 60 s from a git revision on Windows | .NET tool; about 6 s for 250 projects, 28 s for 1,000 |
| Maintenance | This repository | MIT, effectively one maintainer, 12 open issues, open crash #203 on deleting a nested `Directory.Build.props` |

Adopting dotnet-affected would add a second definition of "affected" that misses run-time inputs. CI already relies on those inputs to stay correct. The selector is not the gap. The gaps are:

- the local loop does not call the selector;
- the local loop does not honour the tiers;
- concurrent local runs on one machine do not coordinate.

This spec closes those three gaps. Measured for PR #6409:

- the PR-tier selection is 8 projects, about 10 minutes run one after another by CI's figures;
- the whole selection is 18 projects, more than 60 minutes;
- one hand-picked project under contention ran 2 h 20 m.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - One command runs exactly the PR-tier tests a change reaches (Priority: P1)

An agent (or a human) in a review loop runs one documented command in its worktree. The command works out the changed paths against the PR base, including uncommitted edits. It prints which test projects those paths reach and why, then runs the PR-tier ones as whole projects and reports executed against listed test counts.

**Why this priority**: The review skill already requires "affected suites as whole projects". Without a tool, sessions either guess too narrowly or pull in integration-tier projects that take half an hour each.

**Independent Test**: Check out the parent of PR #6409's merge commit, apply its diff, run the command, and compare the selected projects with what CI's `Plan tiers` selects for the same range.

**Acceptance Scenarios**:

1. **Given** a worktree whose diff against its base is PR #6409's, **When** the command runs with defaults, **Then** it selects the eight PR-tier test projects listed in the example above and no integration-tier project. It names the ten integration-tier projects it skipped and says how to run them.
2. **Given** the same diff, **When** the command runs with the full-tier option, **Then** it also runs the integration-tier projects, except container suites when no container runtime is available, which it names as not run.
3. **Given** a diff that touches a shared input (for example `Directory.Build.props`, `global.json` or `tools/ci/`), **When** the command runs, **Then** it reports "everything" with the same reason CI gives. It asks for an explicit confirmation flag before it starts a full local run.
4. **Given** a diff that is documentation only, **When** the command runs, **Then** it selects no test project and says so.
5. **Given** uncommitted edits to a test-only file, **When** the command runs, **Then** those edits count as changes.
6. **Given** any selection, **When** the run finishes, **Then** the summary lists, for each project, the tests executed, the tests listed and the duration. A project whose executed count is lower than its listed count is flagged.

---

### User Story 2 - Concurrent sessions on one machine do not thrash or corrupt each other's builds (Priority: P1)

Three sessions, each in its own worktree, start the command at about the same time. They do not each spawn a full set of build workers, they do not read each other's half-written binaries, and a hung test host is ended within a bounded time.

**Why this priority**: The measured hours come mostly from contention and hangs, not from selecting too much (see the example). Selection alone would not have saved the 2 h 20 m run.

**Independent Test**: Start the command in three worktrees with the same diff at once. Compare the wall-clock time of the slowest with a single run, and confirm that every run reports the same counts as the single run.

**Acceptance Scenarios**:

1. **Given** another run of the command is building on the same machine, **When** a second run starts, **Then** it waits for a machine-wide build slot. It prints that it is waiting and for which worktree. It does not start its own build in parallel beyond the configured limit.
2. **Given** a run holds the build slot, **When** its build finishes, **Then** it releases the slot before running tests. Test execution of different worktrees may overlap, up to a separate configured limit.
3. **Given** a run whose process is killed, **When** the next run starts, **Then** the stale slot is detected and reclaimed rather than blocking for ever.
4. **Given** a test host that stops making progress, **When** the configured hang timeout passes, **Then** the run ends that host, collects a hang dump or the hanging test's name, and reports the project as failed with that reason.
5. **Given** the command runs in a worktree, **When** it builds, **Then** all outputs stay inside that worktree. Two worktrees never share `bin/` or `obj/`.
6. **Given** a run, **When** it builds, **Then** each project is built once, and tests run against those binaries without rebuilding per test project.

---

### User Story 3 - Local runs stop rewriting lock files the change did not touch (Priority: P2)

The command restores the way CI does, so a review loop never leaves `packages.lock.json` edits that the change did not cause. When a change does alter references or package versions, the command says which lock files must be regenerated and offers the one command that does it.

**Why this priority**: The rewritten lock files show up in diffs and commits, cause review noise, and can make a later locked-mode CI restore fail.

**Independent Test**: In a clean worktree, run the command on a code-only change and confirm `git status` shows no lock-file change afterwards. Then add a `ProjectReference` and confirm the command stops and names the lock files to regenerate.

**Acceptance Scenarios**:

1. **Given** a change that adds or removes no reference or package, **When** the command runs, **Then** it restores in locked mode and no `packages.lock.json` changes.
2. **Given** a change that adds a `ProjectReference` or changes a package version, **When** the locked restore fails, **Then** the command names the projects whose lock files are stale. It prints the single regenerate command for exactly those projects and runs no tests until they are regenerated.
3. **Given** a regenerate run, **When** it finishes, **Then** only the named projects' lock files changed.

---

### User Story 4 - The review skill and documentation point at the command (Priority: P2)

The `elsa-auto-review-merge` skill (step 5), `docs/skills/catalog.md` ("Auto review loop" and "Merge gate") and `docs/contributing/merging.md#ci-tiers` name the command as the way to establish "affected suites as whole projects". Gate evidence comments quote its summary.

**Why this priority**: Without the pointer, sessions keep picking projects by hand.

**Independent Test**: Follow the skill from "apply surviving findings" to the evidence comment, and confirm it calls the command and pastes its summary.

**Acceptance Scenarios**:

1. **Given** the skill and the two documents, **When** a guard that checks skill links runs (as spec 263's US5 guard does), **Then** each links to the same documentation section, and removing a link fails that guard.
2. **Given** a PR evidence comment produced by the skill, **When** a reviewer reads it, **Then** it shows the base used, the selected projects, the skipped integration-tier projects, and executed against listed counts per project.

---

### User Story 5 - Studio changes select Studio tests the same way (Priority: P3)

A change to a Studio workspace package runs the vitest suites it reaches. CI's selector treats the Studio tree as separate and selects no server test for it, so without this a Studio session still picks its suites by hand. Cut at approval and restored on Joey Barten's instruction the same day (#6426).

**Why this priority**: The sessions that hurt today work on the server converter; Studio sessions benefit next.

**Independent Test**: Change one file in a Studio workspace package and confirm the command runs that package's vitest suite and those of the packages that depend on it, and no unrelated server test project.

**Acceptance Scenarios**:

1. **Given** a change inside a Studio workspace package, **When** the command runs, **Then** it runs the vitest suites of that package and of every workspace package that depends on it, directly or through another package.
2. **Given** a change to a file directly in the Studio root that every package builds with (for example `tsconfig.base.json` or `pnpm-lock.yaml`), **When** the command runs, **Then** it runs every workspace package's suite.
3. **Given** a Studio path that a server test reads by path, **When** the command runs, **Then** that server test project is also selected, as CI does today.
4. **Given** Markdown, a browser test or .NET source under the Studio tree, **When** the command runs, **Then** no vitest suite is selected for it.
5. **Given** a Studio selection, **When** dependencies are installed, **Then** the install follows the lock file and never rewrites it.

---

### User Story 6 - CI starts by itself only for `main` (Priority: P2)

Pull requests into an initiative branch no longer start CI. Their test evidence is the local run's summary. The coordinator starts CI on the initiative branch by hand to prove it before it lands on `main`. Decided by Joey Barten on 2026-12-02 (#6427).

**Why this priority**: Initiative PRs take runner slots for a signal the local run now gives, and CI on those PRs was red for an unrelated reason on 2026-12-02, so nobody could read it.

**Independent Test**: Open a PR into an initiative branch and confirm no `CI` run starts. Start the workflow by hand on the initiative branch and confirm it runs.

**Acceptance Scenarios**:

1. **Given** a PR whose base is an `initiative/*` branch, **When** it is opened or updated, **Then** no `CI` run starts.
2. **Given** an initiative branch, **When** the coordinator starts `CI` by hand on it, **Then** the full tier runs on the branch tip.
3. **Given** a PR to `main`, including the landing PR of an initiative, **When** it is opened or updated, **Then** CI runs as before.
4. **Given** the workflow's pull-request targets, **When** a change adds a base other than `main`, **Then** the workflow guard fails.
5. **Given** the contributor documentation, **When** an implementer or coordinator reads it, **Then** it says that an implementation PR carries the local run summary, and that the coordinator runs CI by hand after each sync and before landing.

---

### Edge Cases

- **No base can be found** (a detached worktree with no upstream and no `main`): the command refuses and says which flag supplies the base. It never guesses "everything" silently.
- **A stacked PR**: the base is the PR's base branch, not `main`, as step 2 of `elsa-auto-review-merge` already requires.
- **A deleted project**: selects everything, as in CI.
- **An affected test project not listed in `test-tiers.json`**: reported with the instruction to add it to a tier, and not run. CI fails on such a project.
- **A diff only under `prototypes/`**: no server project, as in CI.
- **The machine-wide slot holder is in another repository clone**: the slot is per machine, not per repository, because the CPU is shared.
- **A Windows path or a file name with a space or trailing space**: the command reads paths from git with NUL separators and never fails on them. `main` currently holds a root file named " " that Windows cannot check out.
- **The hang timeout fires on a test that is just slow** (for example a Workbench process test): the per-project timeout can be raised in `test-tiers.json` for named projects; the default stays bounded.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The selection MUST be computed by the same code `Plan tiers` uses, so a local run and CI never disagree about which test projects a range reaches. A second, separate definition (including dotnet-affected) MUST NOT be introduced.
- **FR-002**: The local mode MUST diff the working tree, including staged and unstaged changes, against the merge base of HEAD and the PR base. The base is taken from the open PR when there is one, else `main`; a flag overrides it.
- **FR-003**: By default the local mode MUST run only PR-tier test projects, as `tools/ci/test-tiers.json` assigns them. A full-tier option MUST add integration-tier projects. Container suites MUST run only when a container runtime is reachable; otherwise they are named as not run.
- **FR-004**: When the selection is "everything", the command MUST state CI's reason and MUST require an explicit confirmation flag before a full local run.
- **FR-005**: The command MUST build the union of the selected projects once, then run each selected test project against those binaries without restoring or building again.
- **FR-006**: The command MUST hold a machine-wide build slot while it builds, with a configurable number of slots (default 1). A slot left by a dead process MUST be reclaimed automatically.
- **FR-007**: The command MUST cap the parallel build workers per build (default: half the logical cores) and the number of concurrent test executions on the machine (default 2).
- **FR-008**: Every test project run MUST have a hang timeout (default 15 minutes per project, overridable per project in `test-tiers.json`). When it fires, the project MUST be reported failed and the hanging test MUST be named.
- **FR-009**: Restore MUST run in locked mode. A locked-mode failure MUST stop the run and name the projects whose lock files must be regenerated, together with the exact command that regenerates only those.
- **FR-010**: The run summary MUST list the base commit, the changed paths count, the selection reason, and each selected project with its tier, executed tests, listed tests, outcome and duration. It MUST also list the skipped integration-tier projects. The summary MUST be printable as Markdown for a PR evidence comment.
- **FR-011**: `elsa-auto-review-merge` step 5, `docs/skills/catalog.md` and `docs/contributing/merging.md` MUST name the command, and a guard MUST fail when one of those links is removed.
- **FR-012**: The command MUST work on Windows (PowerShell and Git Bash) and Linux, from any worktree of the repository.
- **FR-014**: For a change in a Studio workspace package, the command MUST run the vitest suites of that package and of its dependents in the workspace. A shared file in the Studio root MUST select every package. Dependencies MUST be installed from the lock file without rewriting it.
- **FR-015**: `CI` MUST start by itself only for pull requests to `main` and pushes on `main`. A guard MUST fail when another pull-request base is added. The documentation MUST state the manual run on an initiative branch and who starts it.
- **FR-013**: The selection logic changes MUST be covered by `affected_tests.py --self-test` cases. Any .NET test added for this feature MUST use xUnit only.

### Key Entities

- **Selection**: the base commit, changed paths, the "everything" flag and reason, and the affected test projects split by tier. Produced by the existing selector.
- **Build slot**: a machine-wide lease that names its holder (process, worktree, start time). It is released on exit and reclaimable when the holder is gone.
- **Run summary**: one row per selected project (tier, executed, listed, outcome, duration, hang reason), plus the skipped projects.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: For PR #6409's diff, a local run selects 8 test projects (not 18). On an otherwise idle machine its test phase takes no more than 15 minutes.
- **SC-002**: With three such runs started at once in three worktrees, the slowest finishes within 3 times a single run's wall-clock time, and all three report the same executed counts as the single run.
- **SC-003**: No local test run on the machine lasts longer than its hang timeout plus its build time. A run like the observed 2 h 20 m becomes impossible without a reported hang.
- **SC-004**: Across 10 consecutive review-loop runs on code-only changes, zero `packages.lock.json` files change.
- **SC-005**: For 20 recent merged PRs replayed with the local mode against their recorded ranges, the PR-tier selection equals what `Plan tiers` selected for the same range in every case.
- **SC-006**: After the skill and documentation change, gate evidence comments on new PRs carry the run summary, so a reviewer can see what ran without asking.

## Evidence

Measured on 2026-12-02 on one Windows 11 machine, in a fresh worktree of this branch.

- **Selection (SC-001, selection part).** A one-line edit to `extensions/Elsa3/src/Mapping/Services/Elsa3ExpressionRewriter.cs`, the production file PR #6409 changed, selects the eight PR-tier projects and lists ten integration-tier projects as skipped.
- **A full run of that selection.** Restore 1.5 minutes, cold build 13 minutes, 67 minutes in total. Four projects passed: Elsa3 Mapping (2,890 executed, 44 s), Elsa3 Import EF (105, 1 m 51 s), Architecture Analyzers (22, 1 m 06 s) and Modularity (338, 1 m 32 s). Four did not, none because of the edit:
  - Elsa3 Migration: one failing test on the initiative head, `Elsa3MigrationCodeTableTests.Every_emitted_code_has_an_entry`.
  - Elsa3 Import Integration: stopped at the 15-minute cap; its tests were answering HTTP 408 after about 5 m 50 s each.
  - Architecture and Versioning Calculator: failures that occur only on Windows (#6431). Architecture was stopped at the cap.
- **A warm run.** With the worktree already built, the same edit run with `--only Elsa3.Mapping.Tests` took 4 m 21 s: restore and incremental build 3 m 08 s, 2,890 tests in 43 s.
- **SC-001, time part: not met on this machine.** The test phase took 52 minutes, 30 of them in the two capped projects. The cap did what FR-008 asks: no project ran past 15 minutes.
- **Lock files (US3, SC-004).** The first run stopped at the locked restore and named two stale lock files that were already on the initiative head. `--update-locks` regenerated exactly those two, and they are committed in this PR. No run changed any other lock file.
- **Build slot (US2).** Three separate processes took the one build slot in turn. Each waiting process printed whose build it waited for, and no lock file was left behind.
- **Studio (US5).** A one-line edit in the `studio-backends` package selected that package. The install used the pinned pnpm 11.9.0 from the lock file and changed no file; 4 tests passed; 2 minutes in total.
- **CI trigger (US6).** `test_tiers.py check-workflows` passes with `main` as the only pull-request base and fails when `initiative/**` is added back.

Not measured:

- **SC-002.** Three full runs at once in three worktrees were not run, because each needs a 13-minute cold build. The slot is proven with three processes, not with three builds.
- **SC-005.** The replay of 20 merged PRs against `Plan tiers` was not run. The local mode calls the same `decide` function on the same graph code; the difference is the diff range, which adds uncommitted and untracked files.

## Assumptions

- Sessions keep using separate git worktrees (`../w-<n>`) and default in-tree `bin/` and `obj/`. That is enough to separate outputs; a shared artifacts folder is not needed.
- A shared MSBuild node reuse or build server across worktrees is not attempted. Its gain is small next to the contention cost, and node reuse across worktrees risks loading another worktree's task assemblies.
- The 15-minute default hang timeout is above the longest single PR-tier project's CI duration (Architecture, about 4.5 minutes). Integration-tier projects that need more are listed in `test-tiers.json`.
- The machine-wide slot uses a lock file in the user's temp folder. Nothing on the machine other than this command needs to respect it.
- The initiative CI failure (oversized evidence file, generated maps) is fixed separately. This spec does not depend on it, but it is why local evidence matters for initiative PRs today.

## Out of Scope

- Changing CI's selection, tiers or sharding (spec 263, #3787). Only the pull-request trigger changes (User Story 6).
- Adopting dotnet-affected or any other external selector.
- Making slow tests faster.
- Studio browser (Playwright) tests and Studio .NET tests in the local mode.
