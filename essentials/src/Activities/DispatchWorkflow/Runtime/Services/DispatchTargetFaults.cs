using Elsa.Activities.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Diagnostics;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Services;

/// <summary>The fault of a step whose target expression names no workflow it may start (<see cref="WorkflowTargetFault"/>).</summary>
internal static class DispatchTargetFaults
{
    public static ActivityFault NoId() => new(WorkflowTargetFault.Code, WorkflowTargetFault.NoId());

    public static ActivityFault NotEligible(DispatchTargetRefusal refusal, string definitionId) => new(WorkflowTargetFault.Code, refusal switch
    {
        DispatchTargetRefusal.NotPublished => WorkflowTargetFault.NotPublished(definitionId),
        DispatchTargetRefusal.Ambiguous => WorkflowTargetFault.Ambiguous(definitionId),
        DispatchTargetRefusal.RepublishNeeded => WorkflowTargetFault.RepublishNeeded(definitionId),
        _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Not a reason a dispatch target is refused for.")
    });
}
