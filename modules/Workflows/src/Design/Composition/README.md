# Activity composition

This opt-in Foundation module answers two questions about an authored workflow. **Can this configured activity suspend the caller?** And **does this child satisfy the requirements of its slot?** The first answer depends on what could run. The second also depends on where the author placed the activity.

Consider a Sequence containing an If. Its Then branch delays for three days and its Else branch writes a line.

| Condition | May the Sequence suspend? | Why |
| --- | --- | --- |
| Literal false | No | Only WriteLine participates. |
| Literal true | Yes | Delay participates. |
| An expression | Yes | The condition could select Delay. Elsa never evaluates the expression during inspection. |

A misplaced Complete in the Then branch is still a placement error in a workflow draft, even with a literal false condition. The shared projection preserves all authored children. Each structure handler can separately identify which children could execute.

## Try it in Studio

Run Workbench in Development on this branch and open a workflow definition or a reusable activity graph in Studio. In Designer, choose **Execution** in the inspector. With no step selected the report describes the open container. Select an activity to inspect it independently, including a branch that cannot run under the current condition.

The first answer includes participating children. The list underneath explains each activity’s own contribution. Expand **Source** to see who supplied a fact. Use the crosshair beside a child to open it on the canvas. Try changing the If condition in **Inputs**, then return to **Execution**. A read-only test snapshot is inspected using its captured values.

Studio posts only the selected activity subtree in the same format as a draft. The endpoint requires `workflows/design:read` and returns a non-cacheable explanation. Inspection performs no save, publication or execution. Normal editor autosave still applies to edits. Missing contracts or unsupported structures can give Unknown. A Conflict means trusted declarations disagree. The inspector cannot change the host's provider selection.

## Enable inspection

The Workbench Development profile enables the optional `ActivityComposition` shell feature. Other hosts can omit it. Studio discovers the `activity-inspection` link on `elsa.api.workflow-design` and hides the tab without that link or read permission.

For manual registration, reference this project in a design host with the CLR activity registry, reconciliation, serialization, activity catalog lookup and hashing, structure handlers and draft validation services. The [test host](../../../tests/Design/Composition/Tests/RegisteredHost.cs) shows a minimal setup with in-memory catalog storage.

```csharp
using Elsa.Activities.Composition;
using Elsa.Workflows.Design.Composition;
using Microsoft.Extensions.DependencyInjection;

services.AddActivityComposition();
```

Resolve the scoped service after reconciling the catalog. For a host with Sequence registered, inspect the authored root as follows.

```csharp
var composition = scope.ServiceProvider.GetRequiredService<IActivityComposition>();
var report = await composition.InspectAsync(root, cancellationToken);
var wait = report.Results[MaySuspend.Id];
```

The assessment includes the activity's own fact, the combined answer, contributing paths and provider claims. Inspect `report.Children` for the participating subtrees. Discover available characteristics through `composition.Definitions` and rejected declarations through `composition.Rejected`.

## Require a property of a slot

Inspection alone adds no restrictions. To demonstrate a strict policy, the test host applies the following rule to **every** Sequence in that host. In an application, target the particular container and slot that require uninterrupted execution.

```csharp
using Sequence = Elsa.Activities.Sequence.Activities.Sequence;

services.AddActivityComposition(options =>
    options.Require<Sequence, MaySuspend>(Sequence.ActivitiesSlotName, false));
```

Each child in the named slot must have a proven No. The draft validator distinguishes a possible wait (`Composition/Violation`), missing evidence (`Composition/Unknown`) and disagreement (`Composition/Conflict`). These codes include the characteristic key. With a strict rule enabled, an incomplete traversal or unverifiable target structure produces `Composition/Incomplete`. An unknown slot or invalid provider selection fails configuration when the scoped inspector is resolved. Overlapping checks share results for one pass only.

## Extend the analysis

- An activity can declare a fixed fact with `[Characteristic<MaySuspend>(false, "Inline computation.")]`. For a configurable fact, derive from `CharacteristicDeclarationAttribute`. DispatchWorkflow checks its own WaitForCompletion setting. Omitted or false means the caller only requests a start. True or a dynamic Boolean means the caller may wait. The child's own duration is irrelevant.
- A composite's structure handler can implement `IActivityExecutionProjection`. Return participating occurrences, an empty list for no child execution, or null for unknown execution. Sequence includes every step. If can prune a branch for a known Boolean literal.
- A package can define a Boolean characteristic with a stable key and Any or All aggregation. The [partner assembly](../../../tests/Design/Composition/Partner) references the contracts directly. The host can register a definition with `Define<T>()`, admit named facts with `Trust`, and resolve conflicting external claims with `Select<T>(ActivityVersionKey.For<TActivity>(), provider)`. Selection applies to that version and characteristic. It cannot replace an owner's declaration, including an explicit Unknown. Registration order never decides a dispute.

Inspection uses only matching discoverable CLR contracts. It checks catalog source, stable identities, exact version and hashes of the stored and installed descriptors. A compatible replacement, an unknown execution relationship or background placement cannot by itself prove an inline guarantee. The traversal limit is 64 levels. Extension code runs in process and must be trusted. Keep secrets out of reasons.

## Verify

From the repository root, run

```sh
dotnet restore modules/Workflows/tests/Design/Composition/Tests --locked-mode
dotnet test modules/Workflows/tests/Design/Composition/Tests --no-restore
```

The [registered host tests](../../../tests/Design/Composition/Tests/RegisteredHostTests.cs) exercise Elsa's DraftValidating handler, stale catalog rows, provider disputes and inspection without activating activities. [Placement tests](../../../tests/Design/Composition/Tests/PlacementTests.cs) compare the registered Complete validator with and without the projection. [Inspection tests](../../../tests/Design/Composition/Tests/InspectionTests.cs) emit sample reports.

This innovation project is non-packable. The checks cover design-time evidence and draft diagnostics. A No for MaySuspend makes no guarantee about transaction enlistment, retries, cancellation or external effects. See the [design record](../../../../../prototypes/activity-composition/DESIGN.md) for runtime and authoring directions.
