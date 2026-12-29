# Verify 1269

Run from the repository root after implementation. Proposed commands and fixtures become available with their owning tasks.

1. Run `python3.14 -m unittest discover -s tools/ci -p 'test_backend_coverage.py'` against two tracked fixture revisions. Include a project missing from the solution and a script outside a project.
2. Run `python3.14 tools/ci/backend_coverage.py --base <base> --head <head>`, then `python3.14 tools/ci/backend_coverage.py --full --head <head>`. Confirm one new finding versus both old and new. Repeat and compare normalized output.
3. Replace one test with a case using a different provider. Exercise a split, a justified removal, a missing root and a stale proof. Require explicit outcomes. Restore the evidence and replay the check.
4. Run full mode at the integrated revision and explain the first unresolved result. Trace one representative capability from source through its caller, test and applicable Studio evidence. Keep diagnostic results distinct from sign-off.

5. Retire multiple tests for one behavior using a single record. Leave a retained test undocumented. Verify coverage, remove one case from the record, then restore it and omit a distinct provider risk. Both omissions must be reported. A missing full inventory blocks whole-backend sign-off without invalidating the separate Secrets acceptance result.
