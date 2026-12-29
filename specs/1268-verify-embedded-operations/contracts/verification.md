# Verification contract

| Case | Expected observation |
|---|---|
| Unauthenticated or denied | Distinct ordinary failures, HTTP 401 or 403 respectively, zero mutations |
| Wrong tenant, forged grants | No data or writes, preserve the operation's non-disclosure response |
| Authorized, default or replacement | One check, one invocation, one write and exact success status and body for the fixture |
| Can then revoked call | Two checks, zero writes |
| Opt-in Try | One check, at most one invocation, distinguish missing identity from denial and success |
| No Try opt-in | No generated Try surface |
| Cancellation, stale revision, business refusal or failed store | Preserve the operation failure, no committed mutation in the fixture |
| Missing or conflicting policy | Invalid compilation identifies the operation. Explicit anonymous access compiles |
| Duplicate explicit selection | Fail in either order, including across shell and plain DI |

The dependency suite emits project, target, path, source and installed result. Report unavailable inputs and production generator proof separately from fixture outcomes.
