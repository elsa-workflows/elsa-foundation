# Tasks: Affected tests for local review loops

## Phase 1: Selection (US1)

- [x] T001 `tools/ci/affected_tests.py`: `Tree.worktree(include_untracked=True)`; self-test case for an untracked file
- [x] T002 `tools/ci/local_tests.py`: base resolution (`--base`, open PR, `origin/main`), refusal when none resolves
- [x] T003 Changed paths: merge base to working tree, plus untracked, NUL-separated
- [x] T004 Tier split from `test-tiers.json`: PR tier, integration tier, container suites, untiered test projects
- [x] T005 "Everything" requires `--all`; documentation-only selects nothing; `--select-only`

## Phase 2: Slots and build (US2, US3)

- [x] T006 Slot lease: exclusive create, heartbeat, stale reclaim, waiting message naming the holder's worktree
- [x] T007 Generated solution filter; projects outside the solution built by path
- [x] T008 Locked restore; parse `NU1004`; stop with the regenerate command
- [x] T009 `--update-locks` for exactly the named projects; list the lock files that changed
- [x] T010 One build under the build slot with a capped worker count

## Phase 3: Run and summary (US1, US2)

- [x] T011 Per-project `dotnet test --no-build` under a test slot, blame hang timer, wall-clock cap with process-tree kill
- [x] T012 `localRun` timeouts in `tools/ci/test-tiers.json`
- [x] T013 TRX counters, `--list-tests` count, executed-below-listed flag, quarantine handling
- [x] T014 Markdown summary to stdout and `--summary`
- [x] T015 `--self-test` covering T002–T014 without running `dotnet`

## Phase 4: Pointers and guard (US4)

- [x] T016 `docs/contributing/merging.md`: section "Local affected tests"
- [x] T017 `docs/skills/catalog.md` and `.claude/skills/elsa-auto-review-merge/SKILL.md` name the command and link the section
- [x] T018 `tools/ci/test_tiers.py` `check-docs` fails when a link is missing; self-test case
- [x] T019 `.github/workflows/ci.yml`: run `local_tests.py --self-test`

## Phase 4b: Studio selection (US5) and CI trigger (US6)

- [x] T024 Workspace packages from `pnpm-workspace.yaml`, owners and dependents, shared root files; self-test
- [x] T025 Frozen-lockfile install and `pnpm --filter <package> test` per selected package, vitest JSON counts
- [x] T026 `.github/workflows/ci.yml`: pull requests start CI only for `main`; `check-workflows` enforces it
- [x] T027 `docs/contributing/merging.md` and `docs/contributing/initiatives.md`: local summary as evidence, manual CI after each sync and before landing

## Phase 5: Proof

- [x] T020 Replay PR #6409's diff: the selection equals the spec's eight projects; record the run summary
- [ ] T021 Three concurrent runs in three worktrees; record wall-clock times (not run; three processes proved the slot, see the spec's Evidence)
- [x] T022 `git status` shows no lock-file change after a code-only run
- [x] T023 Set the spec's status to Implemented with the evidence
