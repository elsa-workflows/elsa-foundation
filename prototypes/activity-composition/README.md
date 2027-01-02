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

## Register and inspect

The [design decisions](DESIGN.md) describe the boundary between the proof and future integration. The partner assembly references only Analysis. A host can opt into its console characteristic and supply authority separately.

```csharp
var analysis = new CompositionCatalog()
    .WithSuspension()
    .Define<MayWriteConsole>()
    .Add("Console", ConsoleFacts.Create())
    .Trust("Console")
    .Build(ExecutionRules.Children);

var tree = await new ActivityProjection(structures, catalog).ReadAsync(root);
var report = analysis.Inspect(tree);
var wait = report.Results[MaySuspend.Id];
```

Look at [InspectionTests](Tests/InspectionTests.cs) for a runnable example. Its last test emits JSON for five scenarios to the test output. To capture it, add `--logger "trx;LogFileName=inspection.trx" --results-directory /tmp/elsa-composition` to the test command. The report contains the participating subtree, the effective answers and their sources. Select a child in the report to see that child's own contributions. To inspect an unreachable node independently, analyze that occurrence as a new root.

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

[AuthorityTests](Tests/AuthorityTests.cs) reverses the order of two trusted providers. Both orderings produce the same disagreement on Review. A host selection resolves this for one version and leaves the original analysis unchanged. Neither trust nor explicit selection can override the owner of Delay. The tests also exercise untrusted callbacks, invalid selections, matching claims and abstention.

The [preview example](Partner/SupportsPreview.cs) introduces an All characteristic. Its sample host has no virtual clock. When a timer is reachable, the sequence may suspend and lacks full preview coverage. When only WriteLine can execute, the same sequence cannot suspend and has full coverage.

## How to read the code

- [ActivityProjection](Analysis/ActivityProjection.cs) resolves each version once per projection and keeps a separate occurrence for every placement. A missing handler or traversal depth limit marks that subtree incomplete.
- [Characteristics](Analysis/Characteristics.cs) defines typed characteristics and maps attributes and fluent declarations to one rule representation.
- [CompositionCatalog](Analysis/CompositionCatalog.cs) checks ownership, provider trust and explicit selections before any inspection callback runs.
- [ExecutionAnalysis](Analysis/ExecutionAnalysis.cs) combines the activity's own fact and participating child facts. One Yes decides Any. One No decides All. Otherwise missing evidence prevents a definitive answer. The report retains reasons and disputes, with paths such as `steps/Sequence.Activities/check/If.Then/pause`.
- [ExecutionRules](Foundation/ExecutionRules.cs) supplies the built-in semantics. Literal Boolean conditions select one branch. Dynamic conditions keep both. It never evaluates user expressions. The [strict body policy](Foundation/NonSuspendingBody.cs) distinguishes a possible wait from insufficient evidence.
- [MayWriteConsole](Partner/MayWriteConsole.cs) lives in a separate assembly referencing only the analysis project. It declares its own facts and uses the same child selection and aggregation without any changes to Sequence or If.
- [Placement](Analysis/Placement.cs) propagates an immutable context through all authored slots. A child can inherit, shadow or suppress a provider without changing its siblings. [CompletePlacement](Foundation/CompletePlacement.cs) owns the requirement and translates violations into Elsa diagnostics.

## Limits

The experiment assumes readable structures and a fixed catalog. The adapters describe the tested built-ins by type key and exact fixture version and model inline execution. They do not infer contracts for arbitrary versions or background work. The traversal limit is 64 levels. Unsupported execution relationships remain unknown. The analysis conservatively includes all Sequence steps and does not model faults, cancellation or arbitrary control flow.

Only Boolean Any and All are implemented. The host assigns provider identities and owners in code. These controls assume trusted in-process code. They do not authenticate packages or isolate malicious code. A negative suspension answer says nothing about transaction enlistment, checkpoints, replay safety or external side effects. The parity comparison covers the six workflow fixtures only. No runtime enforcement, publication gate or Studio behavior was tested or changed.
