using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.Runtime.Core.Models;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Services;

/// <summary>
/// The fault of a step whose target expression names no workflow it may start (spec 1255 FR-008). One code; the message
/// carries the reason, the id the expression gave and what to do.
/// </summary>
internal static class DispatchTargetFaults
{
    /// <summary>The expression gave a blank text. A null never reaches the activity: the input contract refuses it.</summary>
    public static ActivityFault NoId() => new(
        DispatchWorkflowDiagnostics.TargetNotEligibleCode,
        $"The target expression of this Dispatch Workflow gave no workflow definition id (reason: {DispatchWorkflowDiagnostics.NoIdReason}). " +
        "It must give the definition id of a workflow that is published when this step runs. Correct the value the expression reads.");

    public static ActivityFault NotEligible(DispatchTargetRefusal refusal, string definitionId)
    {
        var id = definitionId.Length > DispatchWorkflowDiagnostics.MaximumTargetIdLength
            ? definitionId[..DispatchWorkflowDiagnostics.MaximumTargetIdLength] + "…"
            : definitionId;
        var message = refusal switch
        {
            // One text for an unknown id, an unpublished workflow and one published only in another tenant: the step must
            // not reveal which.
            DispatchTargetRefusal.NotPublished =>
                $"The target expression of this Dispatch Workflow gave '{id}', and no workflow with that definition id is published in this tenant (reason: {DispatchWorkflowDiagnostics.NotPublishedReason}). " +
                "Publish that workflow, or correct the value the expression reads.",
            DispatchTargetRefusal.Ambiguous =>
                $"The target expression of this Dispatch Workflow gave '{id}', and that workflow has more than one live published version (reason: {DispatchWorkflowDiagnostics.AmbiguousReason}). " +
                "Leave one publication of that workflow live.",
            DispatchTargetRefusal.RepublishNeeded =>
                $"The target expression of this Dispatch Workflow gave '{id}', and that workflow was published before workflows recorded their declared inputs (reason: {DispatchWorkflowDiagnostics.RepublishNeededReason}). " +
                "Publish that workflow again.",
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, "Not a reason a dispatch target is refused for.")
        };
        return new ActivityFault(DispatchWorkflowDiagnostics.TargetNotEligibleCode, message);
    }
}
