namespace Elsa.Activities.DispatchWorkflow.Runtime.Constants;

/// <summary>The author-facing texts for a target given by an expression.</summary>
internal static class DispatchWorkflowDiagnostics
{
    /// <summary>The draft-validation finding for a target given by an expression (spec 1255 FR-017).</summary>
    public const string ComputedTargetFindingType = "DispatchWorkflow/ComputedTarget";

    /// <summary>The note on the target field (spec 1255 FR-017). The generic editor shows an input's description.</summary>
    public const string ComputedTargetFieldNote =
        "Pick a workflow from the list, or give its definition id with an expression. With an expression: the workflow is chosen when this step runs. " +
        "It can be any workflow published in this tenant, so check a value that comes from a request or from data. " +
        "The version published at that moment runs; a workflow picked from the list keeps the version pinned when this workflow was published. " +
        "Nothing is checked at publication: a value that names no published workflow faults the step.";

    /// <summary>The text of the <see cref="ComputedTargetFindingType"/> warning for one node (spec 1255 FR-017).</summary>
    public static string ComputedTargetWarning(string nodeId) =>
        $"Dispatch Workflow '{nodeId}' chooses the workflow to start with an expression. Three things differ from picking a workflow from the list. " +
        "(1) Reach. The expression can start any workflow published in this tenant. When its value comes from a request or from data, whoever supplies that value chooses the workflow. " +
        "Check the value first, for example against the ids you expect. " +
        "(2) Version. The step starts the version that is published when the step runs. A workflow picked from the list keeps the version that was published when this workflow was published. " +
        "Example: 'acme-handle-order' is republished; a step that picked it from the list keeps starting the earlier version until this workflow is published again, " +
        "and a step that gets 'acme-handle-order' from an expression starts the new version on its next run. " +
        "(3) Nothing is checked at publication. Whether the workflow exists, and whether it declares the inputs this step passes, is only known when the step runs. " +
        "A value that names no published workflow faults the step.";
}
