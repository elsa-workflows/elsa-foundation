using Elsa.Workflows.Runtime.Graph.Exceptions;

namespace Elsa.Workflows.Runtime.Graph.Internal;

public sealed class FlowchartReachabilityAnalyzer
{
    /// <summary>The engine's deliberate flaws; set by <see cref="FlowchartEngines.Create"/>.</summary>
    public FlowchartFlaws Flaws { get; init; }

    public bool CanReach(FlowchartGraph graph, string sourceNodeId, string targetNodeId) =>
        graph.CanReach(sourceNodeId, targetNodeId);

    /// <inheritdoc cref="FlowchartGraph.CanReachForward"/>
    public bool CanReachForward(FlowchartGraph graph, string sourceNodeId, string targetNodeId) =>
        graph.CanReachForward(sourceNodeId, targetNodeId);

    public bool IsBackwardEdge(FlowchartGraph graph, string sourceNodeId, string targetNodeId) =>
        graph.IsBackwardEdge(sourceNodeId, targetNodeId);

    /// <summary>
    /// Refuses a join inside or behind a loop that a branch reaches without passing the loop's head. Every pass has its own
    /// scope, so the join would never pair that branch's arrival with one of a later pass. A loop whose head nothing else
    /// leads into has no way around it.
    /// </summary>
    public void ValidateLoopJoins(FlowchartGraph graph)
    {
        foreach (var loop in graph.Connections
                     .Where(connection => graph.IsBackwardEdge(connection.Source.NodeId, connection.Target.NodeId))
                     .DistinctBy(connection => connection.Target.NodeId, StringComparer.Ordinal))
        {
            var head = loop.Target.NodeId;
            if (graph.GetForwardInboundConnections(head).Count == 0)
                continue;

            var join = graph.Connections
                .Select(connection => connection.Target.NodeId)
                .FirstOrDefault(node =>
                    !StringComparer.Ordinal.Equals(node, head) &&
                    graph.GetForwardInboundConnections(node).Count > 1 &&
                    graph.CanReachForward(head, node) &&
                    graph.CanBeReachedAround(node, head));
            if (join is not null)
                throw new FlowchartExecutionException(
                    $"Flowchart node '{join}' joins the loop that '{loop.Source.NodeId}' closes at '{head}' with a branch that does not pass '{head}'. Its arrivals would belong to different passes of the loop.");
        }
    }
}
