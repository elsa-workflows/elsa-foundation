using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// The engine intrinsics a graph (reusable activity) body may hold as local nodes (spec 1244 FR-008): Set Output, Set,
/// Correlate and Set Name. A compiled local node matches its authored original only when both name the same intrinsic.
/// </summary>
internal static class GraphLocalIntrinsics
{
    public static bool Matches(ExecutableNode consumer, ActivityNode original) =>
        (consumer.IntrinsicKind, original.Intrinsic?.Kind, original.ActivityVersionId) switch
        {
            (WorkflowIntrinsicKind.SetOutput, AuthoredWorkflowIntrinsicKind.SetOutput, "elsa.intrinsic.set-output@1") => true,
            (WorkflowIntrinsicKind.Set, AuthoredWorkflowIntrinsicKind.Set, "elsa.intrinsic.set@1") => true,
            (WorkflowIntrinsicKind.SetCorrelationId, AuthoredWorkflowIntrinsicKind.SetCorrelationId, "elsa.intrinsic.set-correlation-id@1") => true,
            (WorkflowIntrinsicKind.SetInstanceName, AuthoredWorkflowIntrinsicKind.SetInstanceName, "elsa.intrinsic.set-instance-name@1") => true,
            _ => false
        };
}
