using Elsa.Workflows.Runtime.Graph.Models;

namespace Elsa.Workflows.Runtime.Graph.Contracts;

internal interface IFlowchartPolicy
{
    string PolicyKind { get; }
    string DisplayName { get; }
    FlowchartPolicyDecision Execute(IFlowchartPolicyContext context);
}
