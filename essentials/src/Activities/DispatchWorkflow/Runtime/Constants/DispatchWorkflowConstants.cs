using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Constants;

/// <summary>Stable wire and authoring identifiers owned by the DispatchWorkflow activity family.</summary>
public static class DispatchWorkflowConstants
{
    public const string ActivityType = "Elsa.DispatchWorkflow";
    public const string WorkflowDefinitionOptionsKey = "DispatchWorkflow.WorkflowDefinitions";
    public const string PinnedTargetMetadataKey = "Elsa.DispatchWorkflow.PinnedTarget";

    /// <summary>
    /// Marks a compiled node whose target is given by an expression: it carries no pin and no dependency, and the
    /// activity chooses the published workflow when the step runs (spec 1255 FR-010).
    /// </summary>
    public const string ComputedTargetMetadataKey = "Elsa.DispatchWorkflow.ComputedTarget";
    public const string ComputedTargetMetadataValue = "true";
    public const string StartChildIntentKind = WorkflowDispatchLifecycle.StartChildIntentKind;
    public const string CancelChildIntentKind = "Elsa.Activities.DispatchWorkflow.CancelChild";
    public const string ResumeParentIntentKind = WorkflowDispatchLifecycle.ResumeParentIntentKind;
    public const string WaitStimulusType = "Elsa.Activities.DispatchWorkflow.ChildCompleted";
    public const string ParentResumeProviderId = "runtime.dispatch-workflow";
    public const string CompletionResumeTargetId = "resume-target:dispatch-workflow-completed";
}
