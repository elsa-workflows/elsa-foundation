# In-process Actor hosting

Select `WorkflowsRuntimeKernelInProcessHosting` in the default shell for runtime-only hosts. The feature starts the same Actor Foundation owner, restores the same published slots, and serves the same published artifact and source-reference contract as the web host. In-process callers use the shell's `IWorkflowStartDispatcher`.

The built-in SQLite composition uses the existing Runtime EF artifact and publication stores. Configure the Actor store and the workflow control stores through their existing settings, including the Runtime store's recovery continuation setting. The feature composes the Actor Prepare, publication startup, owner startup and stop lifecycle phases.

The [web hosting package](../KernelHosting/README.md) composes the same runtime with the retained REST API and opt-in workflow HTTP ingress. Its existing feature identifiers and package remain the entry point for Workbench and Foundation web profiles.

## Run a code-first composite from a console

A .NET Generic Host can run a workflow it authors at startup. Reference the `Elsa.Workflows.Runtime.KernelInProcessHosting` package and import `Elsa.Workflows.Runtime.KernelHosting` for `WorkflowsRuntimeKernelInProcessHostingFeature`.

Compose the in-process kernel, the design and publishing features, and the activity modules the workflow uses. For a `Sequence` containing `If` and `WriteLine`, enable `ActivitiesSequence`, `ActivitiesControlFlow`, and `ActivitiesPrimitives`. The shell runs their installed activity implementations.

Resolve the installed activity version IDs through `IActivityDefinitionLookup`. Pass them to the authoring helpers. `WorkflowDefinitionCompiler.Compile` currently gives the root Sequence and implicit branch Sequences the placeholder version ID `elsa.sequence@1`. Bind those nodes to the installed Sequence version before invoking the executable compiler. Use the activity structure service to keep child placement and other authored data intact.

```csharp
ActivityNode BindSequences(ActivityNode node)
{
    var bound = node.ActivityVersionId == "elsa.sequence@1"
        ? node with { ActivityVersionId = installedSequenceVersionId }
        : node;
    var slots = structures.ProjectChildren(bound);
    return slots.Count == 0 ? bound : structures.ReplaceChildren(bound, slots.Select(slot =>
        slot with { Activities = slot.Activities.Select(BindSequences).ToArray() }).ToArray());
}
```

Compile the resulting authored state with the shell's `IWorkflowExecutableCompiler`, save the executable with `IWorkflowExecutableStore`, and activate it with `IWorkflowActivationCoordinator`. Use the source reference returned by successful activation when verifying what serves.

Pass a `WorkflowExecutionStartDispatchRequest` from `Elsa.Workflows.Runtime.Core.Models` to `IWorkflowStartDispatcher.DispatchAsync`. Supply `executable.Identity.ArtifactId` as `artifactId` and the caller's identity as `requestedBy`. Set `runKind: WorkflowRunKind.PublishedRun` and `provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference` explicitly.

An `Accepted` value for `receipt.CommandDispatch.Status` confirms dispatch. To check for completion, poll `KernelRuns.GetAsync` with `new ActorRef(receipt.WorkflowExecutionId)`. The [in-process hosting test](../../../../tests/Workflows/Runtime/KernelHost/Tests/KernelInProcessHostingTests.cs) shows the typed call and uses the same 30-second cancellation token for each read and the 50 ms delay between reads.

Once `Run?.View.Header.EndedAt` is set, check that the header's status is `ActorStatus.Finished`. If polling times out, the workflow may still be waiting for an external event. Dispose the shell after its drain completes.

This path replaces the direct Native composite builders from earlier previews. The direct-turn simulator builders are retained in the repository's test support.
