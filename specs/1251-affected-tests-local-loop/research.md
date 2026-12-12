# Research: Affected tests for local review loops

Measurements and the dotnet-affected comparison are in [spec.md](spec.md). This file records the design decisions.

## R1. Selector: reuse `tools/ci/affected_tests.py`

- **Decision**: the local command imports `affected_tests` and calls `build_graph` and `decide`. The only change to the selector is that the working-tree `Tree` can include untracked files.
- **Rationale**: FR-001. One definition of "affected" for CI and local runs.
- **Alternatives**: dotnet-affected v7.0.1 (misses inputs tests read at run time, one maintainer, a second definition); a new MSBuild-graph tool (same objection).

## R2. Diff: merge base to working tree

- **Decision**: changed paths are `git diff --name-only --no-renames -z <merge-base>` (working tree against the merge base, so committed, staged and unstaged edits) plus `git ls-files --others --exclude-standard -z` (untracked). The base is `--base`, else `origin/<baseRefName>` of the branch's open PR (`gh pr view`), else `origin/main`.
- **Rationale**: FR-002; a stacked PR diffs against its own base. NUL separators survive odd file names.
- **Alternatives**: `base...HEAD` as CI does (misses uncommitted edits, which a review loop always has).

## R3. Build once through a generated solution filter

- **Decision**: write `artifacts/local-tests/affected.slnf` (git-ignored) naming the selected test projects that `Elsa.Server.slnx` holds, then `dotnet restore --locked-mode` and `dotnet build --no-restore` on it. A selected project outside the solution is restored and built by its own path. Tests then run with `--no-build`.
- **Rationale**: FR-005. A filter builds each project once in one MSBuild invocation; `dotnet test` per project would evaluate and build the shared closure again each time.
- **Alternatives**: a `Microsoft.Build.Traversal` project (needs an extra SDK package); building the whole solution (minutes more for nothing).

## R4. Machine-wide slots: lock files with a heartbeat

- **Decision**: a slot is a file `<temp>/elsa-local-tests/<kind>-<n>.lock` created with `O_CREAT | O_EXCL`, holding the holder's process id, worktree and start time. The holder touches it every 20 s. A slot is stale, and is reclaimed, when its process is gone or its last touch is older than 120 s. Kinds: `build` (default 1 slot) and `test` (default 2).
- **Rationale**: FR-006, FR-007. Exclusive create is atomic on NTFS and POSIX file systems, needs no library, and works across worktrees and clones. The heartbeat covers a reused process id.
- **Alternatives**: a named mutex (Windows only); `msvcrt`/`fcntl` byte locks (two code paths, and no holder information to print); a shared MSBuild build server (does not bound CPU, and node reuse across worktrees can load another worktree's task assemblies).

## R5. Hang bounds: two timers

- **Decision**: every test run passes `--blame-hang-timeout 10m --blame-hang-dump-type none`, the value CI's `run_shard.py` uses, which ends a single hung test and names it. The runner also enforces a wall-clock cap per project (default 15 minutes; `localRun.projectTimeouts` in `test-tiers.json` overrides it per project) and kills the process tree when it passes.
- **Rationale**: FR-008. The blame timer names the hanging test. The wall-clock cap covers a host that is blocked outside a test, as in the 2 h 20 m run.
- **Alternatives**: only the blame timer (no bound when the host never starts a test); only the cap (no test name).

## R6. Locked restore and lock-file regeneration

- **Decision**: restore with `--locked-mode -p:WarningsNotAsErrors=NU1603`, as CI does. On failure, read the projects from the `NU1004` errors, print `python tools/ci/local_tests.py --update-locks`, and stop. `--update-locks` runs `dotnet restore <project> --force-evaluate` for exactly those projects and lists the lock files that changed.
- **Rationale**: FR-009, US3.
- **Alternatives**: restoring unlocked and reverting lock files afterwards (hides a real stale lock file until CI).

## R7. Counts: TRX counters against `--list-tests`

- **Decision**: executed and failed counts come from the TRX `Counters` element; the listed count from `dotnet test --no-build --list-tests`. A project is flagged when executed is lower than listed. A failed test on the manifest's quarantine list is reported and does not fail the run, as in CI.
- **Rationale**: FR-010 and the merge gate's rule to compare the executed count with the `--list-tests` count.

## R8. Configuration: Debug

- **Decision**: `-c Debug` by default, `--configuration` to change it.
- **Rationale**: sessions already build Debug in their worktrees, so the incremental build is reused. CI stays Release.
