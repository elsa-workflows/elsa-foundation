using Elsa.Workflows.Runtime.Graph.Internal;
using Elsa.Workflows.Runtime.Graph.Models;
using Xunit;

namespace Elsa.Workflows.Runtime.Graph.Tests;

/// <summary>
/// Routing-index guardrail. The routing index that <see cref="FlowchartGraph"/> builds must route exactly as a linear
/// scan of the declared connections does: same successors, same order, same behaviour when nothing matches. Every
/// representative Flowchart shape (straight-line, multi-outcome branch, fan-in join, parallel fork, ordered
/// multi-target, empty) is routed through the index and through the scan written here, for every node and outcome set,
/// with order-sensitive equality. Inbound routing is compared the same way.
/// </summary>
public sealed class FlowchartRoutingTableDifferentialTests
{
    // Outcome sets exercised against every source node in every shape: the default (empty ⇒ Done), single ports,
    // a superset, and a port that matches nothing (the no-match/terminal path).
    private static readonly IReadOnlyCollection<string>[] OutcomeSets =
    [
        [],
        ["Done"],
        ["True"],
        ["False"],
        ["Alt"],
        ["Done", "Alt"],
        ["True", "False"],
        ["does-not-exist"]
    ];

    public static TheoryData<string, FlowchartGraph> Corpus()
    {
        var data = new TheoryData<string, FlowchartGraph>();
        foreach (var (name, graph) in BuildCorpus())
            data.Add(name, graph);
        return data;
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void IndexOutboundRouting_MatchesLinearScan_ForEverySourceAndOutcomeSet(string name, FlowchartGraph graph)
    {
        _ = name;
        foreach (var node in graph.Children)
        {
            foreach (var outcomes in OutcomeSets)
            {
                var byIndex = graph.SelectOutboundConnections(node.NodeId, outcomes);
                var byScan = ScanOutbound(graph, node.NodeId, outcomes);

                Assert.Equal(Fingerprint(byScan), Fingerprint(byIndex));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Corpus))]
    public void IndexInboundRouting_MatchesLinearScan_ForEveryTarget(string name, FlowchartGraph graph)
    {
        _ = name;
        foreach (var node in graph.Children)
        {
            var byIndex = graph.GetInboundConnections(node.NodeId);
            var byScan = graph.Connections.Where(connection => connection.Target.NodeId == node.NodeId).ToArray();
            Assert.Equal(Fingerprint(byScan), Fingerprint(byIndex));
        }
    }

    private static IEnumerable<(string Name, FlowchartGraph Graph)> BuildCorpus()
    {
        yield return ("straight-line", Graph(["a", "b", "c"],
            [Connection("a", "b"), Connection("b", "c")]));

        yield return ("multi-outcome-branch", Graph(["a", "b", "c"],
            [Connection("a", "b", "True"), Connection("a", "c", "False")]));

        yield return ("fan-in-join", Graph(["a", "b", "c"],
            [Connection("a", "c"), Connection("b", "c")]));

        yield return ("parallel-fork", Graph(["a", "b", "c"],
            [Connection("a", "b"), Connection("a", "c")]));

        // Multiple same-source, same-port connections in a fixed order — the order-preservation case.
        yield return ("ordered-multi-target", Graph(["a", "b", "c", "d"],
            [Connection("a", "d"), Connection("a", "b"), Connection("a", "c")]));

        yield return ("mixed-ports", Graph(["a", "b", "c", "d"],
            [Connection("a", "b", "Done"), Connection("a", "c", "Alt"), Connection("a", "d", "Alt")]));

        yield return ("empty", Graph(["a", "b"], []));
    }

    private static FlowchartGraph Graph(IReadOnlyList<string> childIds, IReadOnlyList<FlowchartConnection> connections) =>
        FlowchartGraph.From([.. childIds.Select(id => new FlowchartNode(id))], new FlowchartStructure(connections, childIds.FirstOrDefault()));

    // A completion without outcomes routes as Done.
    private static FlowchartConnection[] ScanOutbound(FlowchartGraph graph, string source, IReadOnlyCollection<string> outcomes)
    {
        IReadOnlyCollection<string> routed = outcomes.Count == 0 ? ["Done"] : outcomes;
        return [.. graph.Connections.Where(connection => connection.Source.NodeId == source && routed.Contains(connection.Source.Port))];
    }

    private static (string, string, string, string?)[] Fingerprint(IReadOnlyCollection<FlowchartConnection> connections) =>
        connections
            .Select(connection => (connection.Source.NodeId, connection.Source.Port, connection.Target.NodeId, connection.Id))
            .ToArray();

    private static FlowchartConnection Connection(string source, string target, string? port = null) =>
        new(new FlowchartEndpoint(source, port), new FlowchartEndpoint(target));
}
