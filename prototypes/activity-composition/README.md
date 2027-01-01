# Activity composition experiment

Can Elsa tell whether a configured activity may suspend the current run, and can it use the same authored tree to check where an activity belongs?

This local experiment uses Foundation's activity nodes, catalog lookup contract and registered Sequence and If structure handlers. It leaves the engine, activity modules, publication pipeline and Studio unchanged.

## Reproduce

From the repository root with the repository's .NET SDK, run

```sh
dotnet restore prototypes/activity-composition/Tests --locked-mode
dotnet test prototypes/activity-composition/Tests --no-restore
```

The tests use an in-memory activity catalog populated with type keys from Elsa activities. They require no database or running host.

## What the proof showed

In [ExecutionTests](Tests/ExecutionTests.cs), the same child definition contains a three-day Delay. Analyzed separately, the child may suspend. The caller's answer depends on its own DispatchWorkflow inputs.

| WaitForCompletion | May the caller suspend here? | Reason |
| --- | --- | --- |
| Omitted or false | No | The caller only requests the start. |
| True | Yes | The caller waits for the child's terminal result. |
| Boolean input | Yes | The value could be true when the activity runs. |

These are design-time assessments. The test links the child by definition ID and never publishes, resolves or starts a child run.

[BoundaryTests](Tests/BoundaryTests.cs) puts Delay and Complete together in the Then branch of an If with a literal false condition. The Else branch writes a line. The unreachable timer contributes no wait. Complete still needs an enclosing reusable activity, so its placement is invalid in a workflow draft. **Share the projection and let each rule choose which children matter.**

[PlacementTests](Tests/PlacementTests.cs) compares ordered validation errors with the actual draft validator registered by GraphActivitiesDesignFeature. The six cases cover root, nested, unreachable, multiple, ordinary and unresolved nodes. The test checks the node path, type, message and severity through record equality. It separately checks the blocking severity predicate. An unresolved version produces no placement error in either implementation and is also recorded as incomplete by the prototype. Reusable graph context is supplied explicitly in a separate test. The graph provider retains responsibility for validating graph bodies and outcomes.

## How to read the code

- [ActivityProjection](Analysis/ActivityProjection.cs) resolves each version once per projection and keeps a separate occurrence for every placement. A missing handler or traversal depth limit marks that subtree incomplete.
- [ExecutionAnalysis](Analysis/ExecutionAnalysis.cs) combines the activity's own fact and participating child facts. One Yes is sufficient. Otherwise any Unknown prevents a No. Evidence retains both possible waits and missing information, with paths such as `steps/Sequence.Activities/check/If.Then/pause`.
- [ExecutionRules](Foundation/ExecutionRules.cs) supplies the built-in semantics. Literal Boolean conditions select one branch. Dynamic conditions keep both. It never evaluates user expressions. The [strict body policy](Foundation/NonSuspendingBody.cs) distinguishes a possible wait from insufficient evidence.
- [MayWriteConsole](Partner/MayWriteConsole.cs) lives in a separate assembly referencing only the analysis project. It declares its own facts and uses the same child selection and aggregation without any changes to Sequence or If.
- [Placement](Analysis/Placement.cs) propagates an immutable context through all authored slots. A child can inherit, shadow or suppress a provider without changing its siblings. [CompletePlacement](Foundation/CompletePlacement.cs) owns the requirement and translates violations into Elsa diagnostics.

## Limits

The experiment assumes readable structures and a fixed catalog. The adapters describe the tested built-ins by type key and model inline execution. They do not infer contracts for arbitrary versions or background work. The traversal limit is 64 levels. Unsupported execution relationships remain unknown. The analysis conservatively includes all Sequence steps and does not model faults, cancellation or arbitrary control flow.

This proves one aggregation rule for questions of the form “could any participating activity do this?” It does not establish a general effect system. A negative suspension answer says nothing about transaction enlistment, checkpoints, replay safety or external side effects. The parity comparison covers the six workflow fixtures only. No runtime enforcement, publication gate or Studio behavior was tested or changed.
