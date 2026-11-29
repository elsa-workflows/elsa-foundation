# Contract: the `Complete` activity in an activity-graph body

This is the contract that emitters (Studio, spec 236's converter, REST clients) write against.

## Authored node

```json
{
  "nodeId": "exit-fail",
  "activityVersionId": "<catalog version id of Elsa.Activities.Graph.Runtime.Activities.Complete>",
  "inputs": [
    {
      "referenceKey": "outcome",
      "value": { "value": "fail", "expressionType": "Literal" }
    }
  ]
}
```

- **Type key**: `Elsa.Activities.Graph.Runtime.Activities.Complete`. Resolve the version id from the activity
  catalog, as for any CLR activity.
- **Input key**: `outcome`.
- **Value**: exactly one literal string, the **reference key** of an emitted public outcome in the reusable
  activity's contract (`contract.outcomes[].referenceKey`). It is not the outcome's display name. Expressions,
  arrays and blank values are rejected.
- **Amendments**: spec 1208 FR-032 adds `outcomes`, a literal list of reference keys. Spec 1248 adds
  `computedOutcome`, an expression whose run-time value is `null` (`done`), an outcome's reference key or name, or a
  list of them; publication counts it as reaching every emitted outcome, and the boundary checks the value. It is
  exclusive with `outcome` and `outcomes` (`activity.graph.complete.outcome-conflict`) and must be an expression
  (`activity.graph.complete.computed-outcome-expression-required`). At run time a value that is no outcome faults the
  node (`activity.graph.complete.computed-outcome-invalid`), and a name the boundary does not emit faults the boundary
  (`activity.graph.complete.outcome-unknown`).
- **Placement**: anywhere in the body of a schema-2 activity graph, at any depth, in any child slot of any
  composite. A `Complete` node may also be the root of the body.
- **Connections**: the node has no outcome ports, and nothing connected after it ever runs.

## Contract outcomes and mappings, schema 2

- Every emitted boundary outcome must be reachable through at least one `outcomeMappings` entry (natural completion
  of the entry) **or** at least one `Complete` node.
- A graph may have no `outcomeMappings` at all when every outcome is reached through `Complete` nodes. If its body
  then ends naturally without reaching a `Complete` node, the boundary faults at run time with
  `activity.graph.entry-completed-without-mapping`.

## Run-time semantics

- **Target**: the nearest enclosing reusable activity (graph boundary) completes with the chosen outcome.
  Intermediate composites, including loops and Parallel, are bypassed. A nested reusable activity is its own nearest
  boundary.
- **Remaining body**: every other live execution in the body is cancelled durably in the same commit. Its
  bookmarks, durable timers and queued work are deleted.
- **Outputs**: public outputs come from the existing `outputMappings`, evaluated at the moment of exit. A missing
  required output faults the completion.
- **Several exits**: the first committed exit wins. Later exits, and a later natural completion, are ignored.
- **`Break`**: unchanged and unrelated.

## Diagnostics

| Code | When |
|---|---|
| `activity.graph.complete.outcome-literal-required` | Publish: `outcome` is not one literal string |
| `activity.graph.complete.outcome-unknown` | Publish: names no emitted boundary outcome. Run time: the descriptor has no such key (safety net). |
| `activity.graph.complete.schema-unsupported` | Publish: `Complete` in a schema-1 body |
| `activity.graph.outcome-mapping-required` | Publish: an emitted outcome is reached by neither a mapping nor a `Complete` node |
| `Graph/CompleteOutsideGraph` | Workflow draft validation and draft promotion: `Complete` in a plain workflow. The headless `definitions/submit` endpoint runs no draft validators, so a submitted plain workflow relies on the run-time fault below. |
| `activity.graph.complete.outcome-required` | Run time: blank `outcome` |
| `runtime.ancestor-notification.target-not-found` | Run time: no enclosing graph boundary |
| `activity.graph.entry-completed-without-mapping` | Run time: natural completion with no mapping, in a body whose outcomes come only from `Complete` |
