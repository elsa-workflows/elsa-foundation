# Suites

One row per suite file under `tests/` (spec 1235, data-model.md). Results: see data-model.md for the allowed values.

| Suite | Definitions | Elsa 3 result | Elsa 4 result | Last run |
|---|---|---|---|---|
| `branching/fork-parallel-tests.json` | branching-fork-parallel.json | pass | blocked: JOIN (#4193; `ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED`: WaitAny join whose branches can run at the same time) | 11, 29 |
| `branching/if-then-else-tests.json` | branching-flows.json | pass | pass (run 47, migration host) | 11, 47 |
| `branching/implicit-tests.json` | branching-implicit.json | excluded (coordinator, 2026-11-24: re-evaluate on Elsa 4) | excluded | 4 |
| `branching/join-wait-all-active-tests.json` | branching-wait-all-active.json | excluded (coordinator, 2026-11-24: re-evaluate on Elsa 4) | excluded | 4 |
| `branching/join-wait-all-tests.json` | branching-wait-all.json | pass | blocked: JOIN (#4193; `ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED`: WaitAll join where not every branch provably runs) | 11, 29 |
| `branching/join-wait-any-tests.json` | branching-wait-any.json | pass | blocked: JOIN (#4193; `ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED`: WaitAny join whose branches can run at the same time) | 11, 29 |
| `branching/switch-match-any-mode-tests.json` | branching-flows.json | fails on the run set: the adjusted copy fixes the mode to MatchFirst, so only one of the two cases runs (run 45); waiting on spec 1246 (Switch mode set by an expression, PR #6270), then the copy goes (Joey, 2026-11-29) | waiting on spec 1246 (Switch mode set by an expression, PR #6270) | 11, 47 |
| `branching/switch-match-first-mode-tests.json` | branching-flows.json | pass | pass (run 47, migration host) | 11, 47 |
| `branching/switchflow-case-default-tests.json` | branching-flows.json | pass | pass (run 47, migration host) | 11, 47 |
| `branching/switchflow-case-fail-tests.json` | branching-flows.json | pass | pass (run 47, migration host) | 11, 47 |
| `composition/bulk-dispatch-workflow-channels-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 49, run set) | fails (run 50, 1/5): children reach their end state 10 to 20 s after start (all ended as expected), but the suite checks right after the root answers and the Elsa 4 wait template does not wait (W1): dispatch latency, the #6232 latency session | 11, 50 |
| `composition/bulk-dispatch-workflow-handling-handling-await-completion-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 52, run set, W5) | fails (run 51, 1/3): with W5 the awaited call's 202 passes; the root is still running when the suite looks (it completes about 36 s later), so the WriteHttpResponse lookup finds nothing yet: dispatch latency, the #6232 latency session; the `StatusCode` activity-state read in both datasets needs value capture (#5647) | 11, 52 |
| `composition/bulk-dispatch-workflow-handling-handling-correlation-id-function-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 49, run set) | pass (run 50, migration host) | 11, 50 |
| `composition/bulk-dispatch-workflow-handling-handling-input-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 49, run set) | fails (run 50, 1/2): value capture (#5647), the input is a snapshot tree, not plain JSON | 11, 50 |
| `composition/bulk-dispatch-workflow-handling-handling-on-completed-callbacks-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 49, run set) | fails (run 50, 1/3): children reach their end state 10 to 20 s after start (all ended as expected), but the suite checks right after the root answers and the Elsa 4 wait template does not wait (W1): dispatch latency, the #6232 latency session | 11, 50 |
| `composition/dispatch-workflow-awaitCompletion-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass | not the response window (with the window at 2 min the call still answers 202 `workflow-response-not-produced` after 11-19 s, 2026-11-29): the root suspends to await the child and the HTTP context is lost, as in Elsa 3 (its suite note: HttpContext switching; Elsa 3 answers an empty default 200). Proposed: engine value as W5, awaiting Joey | 11, 41 |
| `composition/dispatch-workflow-channels-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass | blocked: value capture (#5647): its output assertion reads the dispatched result; run 38: the restored `result` capture converts (spec 1245); the root completed after 67 s at 86 % CPU (child started 11 s after the root, ran 24 s, root resumed 32 s after the child completed), so the 30 s synchronous response window closed first (load; the resume lag to confirm on a quiet run) | 11, 38 |
| `composition/dispatch-workflow-handling-input-output-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass | not the response window (with the window at 2 min the call still answers 202 `workflow-response-not-produced` after 11-19 s, 2026-11-29): the root suspends to await the child and the HTTP context is lost, as in Elsa 3 (its suite note: HttpContext switching; Elsa 3 answers an empty default 200). Proposed: engine value as W5, awaiting Joey | 11, 41 |
| `composition/execute-workflow-tests.json` | composition-execute-workflow-root.json, composition-execute-workflow-sub-workflow.json | pass | blocked: #6073 (an HTTP-triggered workflow cannot await a child and answer the same request; open, ga-blocker). Elsa 3's Execute Workflow ran the child inline and answered with its output; spec 1245 makes it an awaited dispatch, so the root suspends and answers 202 `workflow-response-not-produced` after 11-19 s, not a window timeout (2026-11-29) | 11, 41 |
| `composition/workflow-as-activity-tests.json` | composition-workflow-as-activity-root.json, composition-workflow-as-activity-sub.json | pass | waiting on spec 1244 (graph-body intrinsics, PR #6272; the Set Output no longer stops the sub, pre-check 2026-11-29) and spec 1248 (Complete outcome set by an expression, PR #6274, #6273); once both land, the `unknown` dataset meets a run-time fault (undeclared outcome) where Elsa 3 answered a silent 200, so that expectation becomes an engine value with migration guidance, as W2 and W5 (coordinator agreed 2026-11-29; Elsa 4 faults naming the value and the declared outcomes); made and verified once 1244 and 1248 merge | 11, 29 |
| `correlate/correlate-guid-tests.json` | correlate-guid.json | pass | pass (run 47, migration host) | 11, 47 |
| `events/basic-event-tests.json` | events-listener.json, events-publisher.json | pass | blocked: value capture (`output.EventListenerCorrelationIdentifier`, `output.Result`: Elsa 4 returns snapshot trees, no plain-JSON read) | 11, 29 |
| `http/form-files-tests.json` | http-endpoints.json | fails on the run set: the adjusted copy drops the file reads (run 45); waiting on the form-files spec (HttpEndpoint file upload and resource variables, #3194), then the copy goes (Joey, 2026-11-29) | waiting on the form-files spec (HttpEndpoint file upload and resource variables, #3194); the adjusted copy drops the file reads, so the response holds no files | 11, 46 |
| `http/headers-tests.json` | http-endpoints.json | fails on the run set: the adjusted copy sets the response headers from a script, and Elsa 3 then stores the header as an array where the suite expects a string (run 45, 3/4) | value capture (#5647) | 11, 47 |
| `http/multiple-supported-methods-tests.json` | http-endpoints.json | pass | pass | 11, 29 |
| `http/query-parameter-tests.json` | http-endpoints.json | pass | pass | 11, 29 |
| `http/request-body-tests.json` | http-endpoints.json | pass | pass (XML case per engine, suite-changes W2) | 11, 31 |
| `http/route-parameter-tests.json` | http-endpoints.json | pass | pass | 11, 29 |
| `javascript/array-methods-tests.json` | javascript-array-methods.json | pass | pass (run 46, migration host) | 11, 46 |
| `javascript/date-methods-tests.json` | javascript-date-methods.json | pass | pass (made-compatible copy, runs 34 and 37) | 11, 37 |
| `javascript/elsa-functions-tests.json` | javascript-elsa-functions.json | pass | pass (made-compatible copy, run 37) | 11, 37 |
| `javascript/json-methods-tests.json` | javascript-json-methods.json | pass | pass | 11, 29 |
| `javascript/object-methods-tests.json` | javascript-object-methods.json | pass | pass (made-compatible copy, run 40) | 11, 40 |
| `javascript/variable-changes-tests.json` | javascript-variable-changes.json (S-15 addition, W3) | pass (v7, v8) | pass (run 40): the alias change leaves the array unchanged on Elsa 3 and changes it on Elsa 4, with two `VF-WRITE-001` warnings | 40 |
| `javascript/script-handler-functions-tests.json` | javascript-script-handler-functions.json | pass (base64 cases; `getConfiguration` cases removed, B14) | pass (made-compatible copy, runs 34 and 36) | 11, 36 |
| `javascript/specialized-methods-tests.json` | javascript-specialized-methods-workflow.json | pass | pass (run 46, migration host; #5687 fixed by #6241) | 11, 46 |
| `logging/logging-tests.json` | logging-workflow.json | pass | blocked: value capture (#5647): with the #5894 local copy (approved 2026-11-28) the workflow runs and responds; reading the HttpEndpoint's `outputs.ParsedContent` fails (run 41, 3/7) | 11, 41 |
| `performance/baseline-dispatch-tests.json` | performance-baseline-dispatch-sub.json, performance-baseline-dispatch.json | excluded | excluded | - |
| `performance/big-data-tests.json` | performance-bigdata.json | pass | blocked: value capture (`output.OutputData`, `activityState.Value`/`OutputValue`, `outputs.Result`: snapshot trees; 10 782 items also exceed the snapshot limits) | 11, 29 |
| `performance/commit-after-every-activity-tests.json` | performance-commit-after-every-activity.json | pass | blocked: value capture (#5647) and load: with the template fix (run 42) the 1000-pass loop runs with its input and the start call exceeds JTest's 100 s; the suite then reads the loop variable's value | 11, 41 |
| `performance/concurrency-tests.json` | performance-concurrency.json, simple-write-hello-world.json | pass | blocked: #6232 and value capture (#5647): since #6067 the definition publishes; with the template fix (run 42) all 300 children are dispatched but only 199 start, 101 StartChild outbox items stay undelivered; the suite also reads the workflow output `DispatchCorrelationIdentifier`, a value read | 11, 41 |
| `single-outcome/single-outcome-tests.json` | single-outcome-activities.json | pass | incompatible (`ELS3-ACTIVITY-NO-COUNTERPART`: ParallelForEach) | 11, 29 |
| `storage-drivers/variables-tests.json` | storage-drivers-variables-root-workflow.json, storage-drivers-variables-sub-workflow.json | pass | blocked: #3023 (reusable workflow holds `SetOutput`) | 11, 29 |

## Notes

- `performance/baseline-dispatch-tests.json` and its two definitions are excluded from acceptance (spec Q13).
- **Excluded, to re-evaluate on Elsa 4**: `branching/implicit-tests.json` and `branching/join-wait-all-active-tests.json`,
  with their definitions `branching-implicit.json` and `branching-wait-all-active.json` (coordinator decision,
  2026-11-24). Both encode implicit-merge and `WaitAllActive` join behaviour that 3.6.3 does not show (baseline
  failures B1–B8). What Elsa 4 should do there is decided with the JOIN work (#4193); these suites, or Elsa 4-only
  workflows and suites written for that decision, come back then. They are not run on either engine until then.
  The acceptance set is now 39 suites and 32 definitions.
- `javascript/specialized-methods-tests.json` carries a `workflowDefinitionId` global of `c7576b41b8d5185e`, which is the logging workflow's id; the suite runs `javascript-specialized-methods-workflow.json` through its endpoint.
- Corpus defect for the write-back to the origin repository (T047): `branching/switchflow-case-default-tests.json` and
  `switchflow-case-fail-tests.json` list `{{ $.globals.activityIds.httpResponse_Final }}` among the activities that must not
  run, but the key is `writeHttpResponse_Final`, so the entry resolves to nothing. Elsa 3's journal filter ignored it, and
  the Elsa 4 template ignores it the same way; the suite is not changed here.
