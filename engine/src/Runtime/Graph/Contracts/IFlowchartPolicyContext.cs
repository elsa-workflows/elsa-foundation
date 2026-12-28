using Elsa.Workflows.Runtime.Graph.Models;

namespace Elsa.Workflows.Runtime.Graph.Contracts;

internal interface IFlowchartPolicyContext
{
    FlowchartPolicyTrigger Trigger { get; }
    FlowchartExecutionState State { get; }
    IReadOnlyCollection<FlowchartConnection> Connections { get; }
    string? CurrentNodeId { get; }
    IReadOnlyCollection<string> OutcomeNames { get; }
}

internal enum FlowchartPolicyTrigger
{
    Start,
    ChildCompleted,
    ChildCanceled,
    ChildFaulted,
    Resume
}
