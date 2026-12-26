using Elsa.Workflows.Runtime.Graph.Exceptions;
using Elsa.Workflows.Runtime.Graph.Contracts;
using Elsa.Workflows.Runtime.Graph.Models;

namespace Elsa.Workflows.Runtime.Graph.Internal.Policies;

internal static class FlowchartPolicyConnectionSelector
{
    public static IReadOnlyCollection<FlowchartPolicyCommand> ScheduleMatchingOutbound(IFlowchartPolicyContext context)
    {
        var outcomes = NormalizeOutcomes(context.OutcomeNames);
        var taken = Outbound(context).Where(connection => outcomes.Contains(connection.Source.Port)).ToArray();
        // The same connection declared twice is one answer, not two arrivals, and stays refused as on the routing path.
        if (taken.Select(connection => (connection.GetId(), connection.Target.NodeId)).Distinct().Count() != taken.Length)
            throw new FlowchartExecutionException($"Flowchart completion for child executable node '{context.CurrentNodeId}' takes one connection twice.");
        return taken
            .DistinctBy(connection => connection.Target.NodeId, StringComparer.Ordinal)
            .Select(ToScheduleCommand)
            .ToArray();
    }

    public static IReadOnlyCollection<FlowchartPolicyCommand> ScheduleAllOutbound(IFlowchartPolicyContext context) =>
        Outbound(context).DistinctBy(connection => connection.Target.NodeId, StringComparer.Ordinal).Select(ToScheduleCommand).ToArray();

    private static IEnumerable<FlowchartConnection> Outbound(IFlowchartPolicyContext context) =>
        string.IsNullOrWhiteSpace(context.CurrentNodeId)
            ? []
            : context.Connections.Where(connection => StringComparer.Ordinal.Equals(connection.Source.NodeId, context.CurrentNodeId));

    // One command per distinct target (spec 1208 Q4, #6726): two taken connections that lead to the same node are two
    // answers from one source, and a join answers per source node, so the node runs once, as on the default routing path.
    private static FlowchartPolicyCommand ToScheduleCommand(FlowchartConnection connection) =>
        new(
            FlowchartPolicyCommandKind.ScheduleNode,
            nodeId: connection.Target.NodeId,
            connectionId: connection.GetId()) { SelectedConnection = connection };

    private static HashSet<string> NormalizeOutcomes(IReadOnlyCollection<string> outcomeNames) =>
        (outcomeNames.Count == 0 ? [FlowchartEndpoint.NormalizePort(null)] : outcomeNames.Select(FlowchartEndpoint.NormalizePort)).ToHashSet(StringComparer.Ordinal);

}
