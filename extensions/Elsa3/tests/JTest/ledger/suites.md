# Suites

One row per suite file under `tests/` (spec 1235, data-model.md). Results: see data-model.md for the allowed values.

| Suite | Definitions | Elsa 3 result | Elsa 4 result | Last run |
|---|---|---|---|---|
| `branching/fork-parallel-tests.json` | branching-fork-parallel.json | pass (run 66) | fails (run 65, 0/3): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `branching/if-then-else-tests.json` | branching-flows.json | pass (run 66) | fails (run 65, 1/3): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `branching/implicit-tests.json` | branching-implicit.json | excluded (coordinator, 2026-11-24: re-evaluate on Elsa 4) | excluded (re-evaluation: #6292) | 4 |
| `branching/join-wait-all-active-tests.json` | branching-wait-all-active.json | excluded (coordinator, 2026-11-24: re-evaluate on Elsa 4) | excluded (re-evaluation: #6292) | 4 |
| `branching/join-wait-all-tests.json` | branching-wait-all.json | pass (run 66) | refused: `ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED` (#4193) (run 65, 0/4) | 65, 66 |
| `branching/join-wait-any-tests.json` | branching-wait-any.json | pass (run 66) | refused: `ELS3-ACTIVITY-GRAPH-JOIN-UNSUPPORTED` (#4193) (run 65, 0/5) | 65, 66 |
| `branching/switch-match-any-mode-tests.json` | branching-flows.json | pass (run 66) | fails (run 65, 1/2): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `branching/switch-match-first-mode-tests.json` | branching-flows.json | pass (run 66) | fails (run 65, 1/4): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `branching/switchflow-case-default-tests.json` | branching-flows.json | pass (run 66) | fails (run 65, 0/2): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `branching/switchflow-case-fail-tests.json` | branching-flows.json | pass (run 66) | fails (run 65, 0/2): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `composition/bulk-dispatch-workflow-channels-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 66) | fails (run 65, 1/5): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `composition/bulk-dispatch-workflow-handling-handling-await-completion-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 66) | fails (run 65, 1/3): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `composition/bulk-dispatch-workflow-handling-handling-correlation-id-function-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 66) | fails (run 65, 1/2): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `composition/bulk-dispatch-workflow-handling-handling-input-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass (run 66) | fails (run 65, 1/2): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`); it also needs a read of an instance's input (#6286) | 65, 66 |
| `composition/bulk-dispatch-workflow-handling-handling-on-completed-callbacks-tests.json` | composition-bulk-dispatch-root-workflow.json, composition-bulk-dispatch-sub-workflow.json | pass on rerun (run 66: a callback was read too early) | fails (run 65, 1/3): converts, but the host skips the definition, so every call answers 404: a Write Line without text is reported as published and then refused (`InputOutput/MissingRequired`) | 65, 66 |
| `composition/dispatch-workflow-awaitCompletion-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass (run 66) | fails (run 65, 1/3): the workflow runs and returns the expected result; the step inputs and outputs the suite reads are not recorded (#5647) | 65, 66 |
| `composition/dispatch-workflow-channels-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass (run 66) | fails (run 65, 1/5): the workflow runs and returns the expected result; the step inputs and outputs the suite reads are not recorded (#5647) | 65, 66 |
| `composition/dispatch-workflow-handling-input-output-tests.json` | composition-dispatch-root-workflow.json, composition-dispatch-sub-workflow.json | pass (run 66) | fails (run 65, 1/3): the workflow runs and returns the expected result; the step inputs and outputs the suite reads are not recorded (#5647) | 65, 66 |
| `composition/execute-workflow-tests.json` | composition-execute-workflow-root.json, composition-execute-workflow-sub-workflow.json | pass (run 66) | fails (run 65, 1/3): the workflow runs and returns the expected result; the step inputs and outputs the suite reads are not recorded (#5647) | 65, 66 |
| `composition/workflow-as-activity-tests.json` | composition-workflow-as-activity-root.json, composition-workflow-as-activity-sub.json | pass (run 66) | pass (run 65) | 65, 66 |
| `correlate/correlate-guid-tests.json` | correlate-guid.json | pass (run 66) | pass (run 65) | 65, 66 |
| `events/basic-event-tests.json` | events-listener.json, events-publisher.json | pass (run 66) | fails (run 65, 1/2): an Event with a correlation id does not start its workflow (#3052) | 65, 66 |
| `http/form-files-tests.json` | http-endpoints.json | pass (run 66) | refused: an HTTP Endpoint with several methods (`definition_unsupported`) (run 65, 0/1) | 65, 66 |
| `http/headers-tests.json` | http-endpoints.json | pass (run 66) | refused: an HTTP Endpoint with several methods (`definition_unsupported`) (run 65, 0/4) | 65, 66 |
| `http/multiple-supported-methods-tests.json` | http-endpoints.json | pass (run 66) | refused: an HTTP Endpoint with several methods (`definition_unsupported`) (run 65, 0/5) | 65, 66 |
| `http/query-parameter-tests.json` | http-endpoints.json | pass (run 66) | refused: an HTTP Endpoint with several methods (`definition_unsupported`) (run 65, 0/1) | 65, 66 |
| `http/request-body-tests.json` | http-endpoints.json | pass (run 66) | refused: an HTTP Endpoint with several methods (`definition_unsupported`) (run 65, 0/4) | 65, 66 |
| `http/route-parameter-tests.json` | http-endpoints.json | pass (run 66) | refused: an HTTP Endpoint with several methods (`definition_unsupported`) (run 65, 0/1) | 65, 66 |
| `javascript/array-methods-tests.json` | javascript-array-methods.json | pass (run 66) | pass (run 65) | 65, 66 |
| `javascript/date-methods-tests.json` | javascript-date-methods.json | pass (run 66) | pass (run 65) | 65, 66 |
| `javascript/elsa-functions-tests.json` | javascript-elsa-functions.json | pass (run 66) | pass (run 65) | 65, 66 |
| `javascript/json-methods-tests.json` | javascript-json-methods.json | pass (run 66) | pass (run 65) | 65, 66 |
| `javascript/object-methods-tests.json` | javascript-object-methods.json | pass (run 66) | pass (run 65) | 65, 66 |
| `javascript/variable-changes-tests.json` | javascript-variable-changes.json (S-15 addition, W3) | pass (run 66) | pass (run 65) | 65, 66 |
| `javascript/script-handler-functions-tests.json` | javascript-script-handler-functions.json | pass (run 66) | pass (run 65) | 65, 66 |
| `javascript/specialized-methods-tests.json` | javascript-specialized-methods-workflow.json | pass (run 66) | pass (run 65) | 65, 66 |
| `logging/logging-tests.json` | logging-workflow.json | pass (run 66) | fails (run 65, 4/7): step values are not recorded (#5647), and the log persistence settings are not converted (#1155) | 65, 66 |
| `performance/baseline-dispatch-tests.json` | performance-baseline-dispatch-sub.json, performance-baseline-dispatch.json | excluded | excluded | - |
| `performance/big-data-tests.json` | performance-bigdata.json | pass (run 66) | fails (run 65, 1/2): the run exceeds the 16 MiB record limit and shows as faulted | 65, 66 |
| `performance/commit-after-every-activity-tests.json` | performance-commit-after-every-activity.json | pass (run 66) | fails (run 65, 1/2): the For loop's last value is not kept after the loop (`ELS3-BEHAVIOUR-LOOP-VALUE-NOT-KEPT`) | 65, 66 |
| `performance/concurrency-tests.json` | performance-concurrency.json, simple-write-hello-world.json | pass (run 66) | pass (run 65) | 65, 66 |
| `single-outcome/single-outcome-tests.json` | single-outcome-activities.json | pass (run 66) | refused: ParallelForEach (#5832) and a number set from JavaScript (`ELS3-SET-VARIABLE-TYPED-FROM-EXPRESSION`) (run 65, 1/11) | 65, 66 |
| `storage-drivers/variables-tests.json` | storage-drivers-variables-root-workflow.json, storage-drivers-variables-sub-workflow.json | pass (run 66) | refused: the Memory storage driver (`ELS3-MEMORY-STORAGE-UNSUPPORTED`, #7141) (run 65, 1/3) | 65, 66 |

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
