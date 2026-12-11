# Contract: `tools/ci/local_tests.py`

```text
python tools/ci/local_tests.py [--base <ref>] [--tier pr|full] [--all] [--only <text>]... [--filter <expression>]
                               [--select-only] [--update-locks] [--configuration Debug|Release] [--no-fetch]
                               [--summary <file>] [--out <dir>]
python tools/ci/local_tests.py --self-test
```

| Option | Meaning |
|---|---|
| `--base <ref>` | The PR base. Default: `origin/<base>` of the branch's open PR, else `origin/main`. |
| `--tier pr` (default) | Run the affected PR-tier test projects; list the affected integration-tier ones as skipped. |
| `--tier full` | Also run the affected integration-tier projects. Container suites run only when `docker info` succeeds. |
| `--all` | Confirm a full run when the selection is "everything". Without it the command stops with exit code 2. |
| `--select-only` | Print the selection and stop. Builds and runs nothing. |
| `--only <text>` | Run only the selected projects whose name contains the text (repeatable). The others are listed as affected and not run. |
| `--filter <expression>` | Pass the expression to `dotnet test --filter`, and to its `--list-tests`, for the projects `--only` keeps (#6437). Needs `--only`; refused (exit 2) while a Studio package is left to run. A project in which the filter matches no test fails. The summary names the filter. |
| `--update-locks` | Regenerate the lock files a locked restore names as stale, then stop. |
| `--no-fetch` | Do not fetch the default base before diffing. |
| `--summary <file>` | Also write the Markdown summary to a file. |
| `--out <dir>` | Results directory; it must be empty. Default `artifacts/local-tests/<UTC timestamp>`. |

Environment: `ELSA_LOCAL_TESTS_BUILD_SLOTS` (default 1), `ELSA_LOCAL_TESTS_TEST_SLOTS` (default 2), `ELSA_LOCAL_TESTS_BUILD_WORKERS` (default half the logical cores), `ELSA_LOCAL_TESTS_LOCK_DIR` (default `<temp>/elsa-local-tests`).

Exit codes:

- `0`: every selected project passed, or nothing is selected.
- `1`: a test, the build or a timeout failed, a project ran fewer tests than it lists, or an affected test project is missing from the manifest.
- `130`: the run was interrupted; its build or test was stopped.
- `2`: the run was refused (no base, "everything" without `--all`, stale lock files, a results directory that is not empty, `--filter` without `--only` or with a Studio package left to run).

`tools/ci/test-tiers.json` gains an optional `localRun` object: `projectTimeoutMinutes` (the default for every project) and `projectTimeouts` (minutes per project path).

Studio: a change in a pnpm workspace package adds that package and its workspace dependents as runs of tier `studio`. Each runs `pnpm --filter <package> test` after one `pnpm install --frozen-lockfile`, under the same slots and time cap. pnpm is started from the path or through `corepack`.

The Markdown summary holds the base ref and merge-base commit, the changed path count, the selection reason, one row per run project (tier, outcome, executed, listed, duration, note), then the skipped projects with the reason.
