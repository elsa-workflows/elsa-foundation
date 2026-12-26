using Elsa.Workflows.Runtime.Graph.Models;

namespace Elsa.Workflows.Runtime.Graph.Internal;

/// <summary>
/// The live routes of one completion. Two selected outcomes may lead to one target (spec 1208 Q4): the arrivals meet at
/// its join, and the last one, which decides, is the route an untaken edge to that target is partitioned by.
/// </summary>
internal sealed class FlowchartSelectedRoutes
{
    private readonly Dictionary<string, (FlowchartConnection Edge, ExecutionPath Arrival)> _byTarget = new(StringComparer.Ordinal);

    public void Record(FlowchartConnection edge, ExecutionPath arrival) => _byTarget[edge.Target.NodeId] = (edge, arrival);

    public (string Scope, string? Iteration)? UntakenPartition(FlowchartConnection edge, (string Scope, string? Iteration) fallback)
    {
        if (!_byTarget.TryGetValue(edge.Target.NodeId, out var selected))
            return fallback;

        // Equivalent declarations represent the already-taken answer. A different answer owed to
        // the same target must meet the live arrival where it actually landed, including scope overrides.
        return selected.Edge.GetAnswerKey() == edge.GetAnswerKey() ? null : (selected.Arrival.ExecutionScopeId, selected.Arrival.IterationKey);
    }
}
