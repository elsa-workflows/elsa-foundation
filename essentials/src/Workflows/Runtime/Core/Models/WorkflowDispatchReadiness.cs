namespace Elsa.Workflows.Runtime.Core.Models;

public enum WorkflowDispatchDurabilityLevel
{
    ProcessLocal = 0,
    Durable = 1
}

public enum WorkflowDispatchReadinessGuarantee
{
    ProcessLocal = 0,
    DurableReady = 1,
    Unsafe = 2,
    DistributedReady = 3
}

public sealed record WorkflowDispatchReadinessComponent(
    string Component,
    WorkflowDispatchDurabilityLevel? Level,
    string ReasonCode);

public sealed record WorkflowDispatchReadinessReport(
    WorkflowDispatchReadinessGuarantee Guarantee,
    bool Ready,
    IReadOnlyCollection<WorkflowDispatchReadinessComponent> Components,
    IReadOnlyCollection<string> ReasonCodes);
