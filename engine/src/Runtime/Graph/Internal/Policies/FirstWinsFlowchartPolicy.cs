namespace Elsa.Workflows.Runtime.Graph.Internal.Policies;

internal sealed class FirstWinsFlowchartPolicy() : MatchingOutboundFlowchartPolicyBase(FlowchartPolicyKinds.FirstWins, "First Wins");
