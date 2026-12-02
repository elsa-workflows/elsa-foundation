# Tasks: Affected tests for local review loops

## Phase 1: Selection (US1)

- [ ] T001 `tools/ci/affected_tests.py`: `Tree.worktree(include_untracked=True)`; self-test case for an untracked file
- [ ] T002 `tools/ci/local_tests.py`: base resolution (`--base`, open PR, `origin/main`), refusal when none resolves
- [ ] T003 Changed paths: merge base to working tree, plus untracked, NUL-separated
- [ ] T004 Tier split from `test-tiers.json`: PR tier, integration tier, container suites, untiered test projects
- [ ] T005 "Everything" requires `--all`; documentation-only selects nothing; `--select-only`

## Phase 2: Slots and build (US2, US3)

- [ ] T006 Slot lease: exclusive create, heartbeat, stale reclaim, waiting message naming the holder's worktree
- [ ] T007 Generated solution filter; projects outside the solution built by path
- [ ] T008 Locked restore; parse `NU1004`; stop with the regenerate command
- [ ] T009 `--update-locks` for exactly the named projects; list the lock files that changed
- [ ] T010 One build under the build slot with a capped worker count

## Phase 3: Run and summary (US1, US2)

- [ ] T011 Per-project `dotnet test --no-build` under a test slot, blame hang timer, wall-clock cap with process-tree kill
- [ ] T012 `localRun` timeouts in `tools/ci/test-tiers.json`
- [ ] T013 TRX counters, `--list-tests` count, executed-below-listed flag, quarantine handling
- [ ] T014 Markdown summary to stdout and `--summary`
- [ ] T015 `--self-test` covering T002–T014 without running `dotnet`

## Phase 4: Pointers and guard (US4)

- [ ] T016 `docs/contributing/merging.md`: section "Local affected tests"
- [ ] T017 `docs/skills/catalog.md` and `.claude/skills/elsa-auto-review-merge/SKILL.md` name the command and link the section
- [ ] T018 `tools/ci/test_tiers.py` `check-docs` fails when a link is missing; self-test case
- [ ] T019 `.github/workflows/ci.yml`: run `local_tests.py --self-test`

## Phase 5: Proof

- [ ] T020 Replay PR #6409's diff: the selection equals the spec's seven projects; record the run summary
- [ ] T021 Three concurrent runs in three worktrees; record wall-clock times
- [ ] T022 `git status` shows no lock-file change after a code-only run
- [ ] T023 Set the spec's status to Implemented with the evidence
