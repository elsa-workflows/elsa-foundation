using Elsa.Activities.Flowchart.Internal;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Graph.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;

namespace Elsa.Activities.Flowchart.Tests;

/// <summary>
/// Spec 238, the start-path rule for a Flowchart: a run started by a trigger enters at that trigger when it is an
/// entry (a direct child with no inbound connection, or the start node), and through the start node otherwise.
/// </summary>
public sealed class FlowchartStartEntryProviderTests
{
    private readonly FlowchartStartEntryProvider _provider = new();

    [Fact]
    public void DirectChildWithoutInboundConnection_IsItsOwnEntry()
    {
        var flowchart = FlowchartExecutableNodes.Create(
            "entry",
            ["node-a", "node-a2", "node-b"],
            [Connection("node-a", "node-a2")],
            startNodeId: "node-a");

        Assert.Equal("node-b", _provider.SelectStartChild(flowchart, "node-b")?.ExecutableNodeId);
    }

    [Fact]
    public void StartNodeWithInboundLoopBack_IsItsOwnEntry()
    {
        var flowchart = FlowchartExecutableNodes.Create(
            "entry",
            ["node-a", "node-b"],
            [Connection("node-a", "node-b"), Connection("node-b", "node-a")],
            startNodeId: "node-a");

        Assert.Equal("node-a", _provider.SelectStartChild(flowchart, "node-a")?.ExecutableNodeId);
    }

    [Fact]
    public void DirectChildWithInboundConnection_ThatIsNotTheStartNode_HasNoEntry()
    {
        var flowchart = FlowchartExecutableNodes.Create(
            "entry",
            ["node-a", "node-b"],
            [Connection("node-a", "node-b")],
            startNodeId: "node-a");

        Assert.Null(_provider.SelectStartChild(flowchart, "node-b"));
    }

    [Fact]
    public void TriggerDeeperThanADirectChild_EntersThroughTheStartNode()
    {
        var flowchart = FlowchartExecutableNodes.Create(
            "entry",
            ["node-a", "node-b"],
            [Connection("node-a", "node-b")],
            startNodeId: "node-a");

        Assert.Equal("node-a", _provider.SelectStartChild(flowchart, "node-nested")?.ExecutableNodeId);
    }

    /// <summary>Publication refuses the graph, so the author hears it before a run reaches the join.</summary>
    [Fact]
    public void JoinBehindALoopThatABranchReachesAroundIt_IsRefusedAtPublication()
    {
        var flowchart = FlowchartExecutableNodes.Create(
            "entry",
            ["start", "head", "gate", "around", "join"],
            [
                Connection("start", "head"), Connection("start", "around"), Connection("head", "gate"),
                Connection("gate", "head", "Again"), Connection("gate", "join"), Connection("around", "join")
            ],
            startNodeId: "start");

        var refusal = Assert.Throws<StructuralPreparationException>(() => _provider.Prepare(flowchart));

        Assert.StartsWith("Flowchart node 'join' joins the loop that 'gate' closes at 'head'", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Feature_RegistersTheProviderForTheFlowchartStructureKind()
    {
        var services = new ServiceCollection();
        new ActivitiesFlowchartFeature().ConfigureServices(services);

        var provider = Assert.Single(services.BuildServiceProvider().GetServices<IStructuralStartEntryProvider>());
        Assert.Equal(FlowchartActivity.StructureKind, provider.StructureKind);
    }

    [Fact]
    public void NoAuthoredStartNode_UsesTheSameFallbackAsTheRuntime()
    {
        var flowchart = FlowchartExecutableNodes.Create(
            "entry",
            ["node-a", "node-b"],
            [Connection("node-b", "node-a")]);

        // Without a startNodeId the start node is the first child with no inbound connection: node-b.
        Assert.Equal("node-b", _provider.SelectStartChild(flowchart, "node-nested")?.ExecutableNodeId);
        Assert.Equal("node-b", _provider.SelectStartChild(flowchart, "node-b")?.ExecutableNodeId);
        Assert.Null(_provider.SelectStartChild(flowchart, "node-a"));
    }

    [Theory]
    [InlineData(TriggerReach.Request, true)]
    [InlineData(TriggerReach.Recurrence, true)]
    [InlineData(TriggerReach.Publish, false)]
    public void Engine_loop_analysis_uses_independent_roots_from_the_composed_start_indexes(TriggerReach reach, bool independent)
    {
        var flowchart = FlowchartExecutableNodes.Create("loop", ["root", "inbound"], [Connection("root", "inbound")]);
        var services = new ServiceCollection();
        services.AddKeyedSingleton<ITriggerIndex>(reach, new TriggerIndex());
        new ActivitiesFlowchartFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var prepared = provider.GetRequiredService<IStructuralStartEntryProvider>().Prepare(flowchart);
        Assert.NotNull(prepared);
        var roots = prepared.Structure.GetProperty("children").EnumerateArray()
            .Where(node => node.TryGetProperty("isTrigger", out var trigger) && trigger.GetBoolean())
            .Select(node => node.GetProperty("nodeId").GetString());

        Assert.Equal(independent ? ["root"] : Array.Empty<string>(), roots);
    }

    private sealed class TriggerIndex : ITriggerIndex
    {
        public string KeyPrefix => "fixture";
        public IReadOnlySet<string> ActivityTypes { get; } = new HashSet<string>(StringComparer.Ordinal) { "leaf" };

        public TriggerCheck Check(IReadOnlyList<ServedTrigger> candidates, IReadOnlyList<ServedTrigger> served) =>
            throw new InvalidOperationException("Preparing a Flowchart must not perform trigger admission.");

        public ValueTask ApplyAsync(IReadOnlyList<ServedTrigger> triggers, long generation, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Preparing a Flowchart must not apply triggers.");
    }

    private static FlowchartConnection Connection(string source, string target, string? port = null) =>
        new(port is null ? new(source) : new(source, port), new(target));
}
