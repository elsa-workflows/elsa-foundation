# Suites

One row per suite file under `tests/` (spec 1235, data-model.md). Results: see data-model.md for the allowed values.

| Suite | Definitions | Elsa 3 result | Elsa 4 result | Last run |
|---|---|---|---|---|
| `branching/fork-parallel-tests.json` | branching-fork-parallel.json | pass (run 59) | blocked: JOIN (#4193; definition refused, 404) | 11, 62 |
| `branching/if-then-else-tests.json` | branching-flows.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `branching/implicit-tests.json` | branching-implicit.json | excluded (coordinator, 2026-11-24: re-evaluate on Elsa 4) | excluded (re-evaluation: #6292) | 4 |
| `branching/join-wait-all-active-tests.json` | branching-wait-all-active.json | excluded (coordinator, 2026-11-24: re-evaluate on Elsa 4) | excluded (re-evaluation: #6292) | 4 |
| `branching/join-wait-all-tests.json` | branching-wait-all.json | pass (run 59) | blocked: JOIN (#4193; definition refused, 404) | 11, 62 |
| `branching/join-wait-any-tests.json` | branching-wait-any.json | pass (run 59) | blocked: JOIN (#4193; definition refused, 404) | 11, 62 |
| `branching/switch-match-any-mode-tests.json` | branching-flows.json | pass (run 59) | pass (run 62, migration host); spec 1246 | 11, 62 |
| `branching/switch-match-first-mode-tests.json` | branching-flows.json | pass (run 59) | flaky (run 60 pass, run 62 3/4): case2 still running when read; intermittent lost sync response and per-step latency (#6302, #6277) | 11, 62 |
| `branching/switchflow-case-default-tests.json` | branching-flows.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `branching/switchflow-case-fail-tests.json` | branching-flows.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `composition/bulk-dispatch-workflow-channels-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 59) | fails (run 62, 1/5): children end as expected but 10-20 s late (#6276, #6277) | 11, 62 |
| `composition/bulk-dispatch-workflow-handling-handling-await-completion-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 59) | fails (run 62, 1/3): the W5 202 passes; the root is still running when read (#6276, #6277) | 11, 62 |
| `composition/bulk-dispatch-workflow-handling-handling-correlation-id-function-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `composition/bulk-dispatch-workflow-handling-handling-input-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 59) | fails (run 62, 1/2): no read for a workflow instance's input (#6286) | 11, 62 |
| `composition/bulk-dispatch-workflow-handling-handling-on-completed-callbacks-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 59) | fails (run 62, 1/3): children end as expected but late (#6276, #6277) | 11, 62 |
| `composition/dispatch-workflow-awaitCompletion-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass (run 59) | fails (run 62, 1/3): the W6 202 passes; the root is still running when read (#6276, #6277) | 11, 62 |
| `composition/dispatch-workflow-channels-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass (run 59) | fails (run 62, 1/5): the child is still running when its result is read (#6276, #6277) | 11, 62 |
| `composition/dispatch-workflow-handling-input-output-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass (run 59) | fails (run 62, 1/3): the W6 202 passes; the root is still running when read (#6276, #6277) | 11, 62 |
| `composition/execute-workflow-tests.json` | composition-execute-workflow-root.json, composition-execute-workflow-sub-workflow.json | pass (run 59) | blocked: #6073 (an HTTP-triggered workflow cannot await a child and answer the same request) | 11, 62 |
| `composition/workflow-as-activity-tests.json` | composition-workflow-as-activity-root.json, composition-workflow-as-activity-sub.json | pass (run 59) | fails (run 62, 4/6): the definitions publish since specs 1244 and 1248; `unknown` (W8) answers 202, not 500 (#6303); `fail` lost its sync response once (#6302); 5/6 in run 60 | 11, 62 |
| `correlate/correlate-guid-tests.json` | correlate-guid.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `events/basic-event-tests.json` | events-listener.json, events-publisher.json | pass (run 59) | fails (run 62, 1/2): the listener instance is not found or not finished within the template's search window (event resume latency, #6276) | 11, 62 |
| `http/form-files-tests.json` | http-endpoints.json | pass (run 59) | pass (run 62, migration host); spec 1247, the form-file reads restored | 11, 62 |
| `http/headers-tests.json` | http-endpoints.json | fails on the run set (run 59, 3/4): the adjusted copy sets the response headers from a script and Elsa 3 stores the header as an array (#6291); W10 compares its one value, rerun pending | fails (run 62, 2/4): request and response headers have no captured value (#6304) | 11, 62 |
| `http/multiple-supported-methods-tests.json` | http-endpoints.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `http/query-parameter-tests.json` | http-endpoints.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `http/request-body-tests.json` | http-endpoints.json | pass (run 59) | pass (run 62, migration host) (XML case per engine, W2) | 11, 62 |
| `http/route-parameter-tests.json` | http-endpoints.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `javascript/array-methods-tests.json` | javascript-array-methods.json | pass (run 59) | flaky (runs 60 and 62, 19/20; runs 46-47 20/20): one case per run answers 202 `workflow-response-not-produced` although the run completes (#6302) | 11, 62 |
| `javascript/date-methods-tests.json` | javascript-date-methods.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `javascript/elsa-functions-tests.json` | javascript-elsa-functions.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `javascript/json-methods-tests.json` | javascript-json-methods.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `javascript/object-methods-tests.json` | javascript-object-methods.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `javascript/variable-changes-tests.json` | javascript-variable-changes.json (S-15 addition, W3) | pass (run 59) | pass (run 62, migration host); the alias change differs by engine as designed (W3) | 40 |
| `javascript/script-handler-functions-tests.json` | javascript-script-handler-functions.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `javascript/specialized-methods-tests.json` | javascript-specialized-methods-workflow.json | pass (run 59) | pass (run 62, migration host) | 11, 62 |
| `logging/logging-tests.json` | logging-workflow.json | pass (run 59) | fails (run 62, 4/7). Focused #6305 replay: 5/7 alone, 4/7 with #6304. The response body and status name are readable, and the set intrinsic has no outputs. Elsa 4 still captures endpoint inputs and response headers excluded in Elsa 3 (#1155). The set intrinsic has no captured Variable input (#6305). | 11, 62 |
| `performance/baseline-dispatch-tests.json` | performance-baseline-dispatch-sub.json, performance-baseline-dispatch.json | excluded | excluded | - |
| `performance/big-data-tests.json` | performance-bigdata.json | pass (run 59) | fails (run 62p, 1/2): the 6 MB values exceed the snapshot limits (#5647) | 11, 62 |
| `performance/commit-after-every-activity-tests.json` | performance-commit-after-every-activity.json | pass (run 59) | fails (run 62p, 1/2): the 1000-pass run exceeds JTest's 100 s (#6277, #6278) | 11, 62 |
| `performance/concurrency-tests.json` | performance-concurrency.json, simple-write-hello-world.json | pass (run 59) | fails (run 62p, 1/3): children start steadily since #6281, but the execute call blocks past JTest's 100 s (#6278, #6277) | 11, 62 |
| `single-outcome/single-outcome-tests.json` | single-outcome-activities.json | pass (run 59) | incompatible: ParallelForEach (spec 1243, parked; definition refused, 404) | 11, 62 |
| `storage-drivers/variables-tests.json` | storage-drivers-variables-root-workflow.json, storage-drivers-variables-sub-workflow.json | pass (run 59) | fails (run 62, 1/3): the definitions publish since spec 1244; the suite expects memory-driver variables not to be persisted, Elsa 4 keeps every variable in elsa.json (#5698). Since then the converter refuses the Memory driver (`ELS3-MEMORY-STORAGE-UNSUPPORTED`), so the pair no longer publishes unchanged | 11, 62 |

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
