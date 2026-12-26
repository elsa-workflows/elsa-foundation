using Elsa.Workflows.Runtime.Graph.Models;

namespace Elsa.Workflows.Runtime.Graph.Contracts;

public interface IFlowchartPolicyContext
{
    FlowchartPolicyTrigger Trigger { get; }
    FlowchartExecutionState State { get; }
    IReadOnlyCollection<FlowchartConnection> Connections { get; }
    string? CurrentNodeId { get; }
    IReadOnlyCollection<string> OutcomeNames { get; }
}

public enum FlowchartPolicyTrigger
{
    Start,
    ChildCompleted,
    ChildCanceled,
    ChildFaulted,
    Resume
}
