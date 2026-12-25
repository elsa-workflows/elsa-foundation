using System.Text.Json;
using Elsa.Activities.Flowchart.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Graph.Internal;
using Kernel.Graph.Internal.Policies;
using Microsoft.Extensions.DependencyInjection;
using FlowchartActivity = Elsa.Activities.Flowchart.Activities.Flowchart;
using Graph = Kernel.Graph.Models;
using GraphException = Kernel.Graph.Exceptions.FlowchartExecutionException;

namespace Elsa.Activities.Flowchart.Internal;

/// <summary>
/// Prepares a compiled Flowchart for the graph engine, and answers the start-path rule (spec 238): a run started by a
/// trigger begins at that trigger when it is an entry of this Flowchart (a direct child with no inbound connection, or
/// the start node), and at the start node when the trigger is deeper.
/// </summary>
public sealed class FlowchartStartEntryProvider(
    [FromKeyedServices(TriggerReach.Request)] IEnumerable<ITriggerIndex> requestStarts,
    [FromKeyedServices(TriggerReach.Recurrence)] IEnumerable<ITriggerIndex> recurringStarts) : IStructuralStartEntryProvider
{
    // These indexes own the independent starts. Static loop analysis takes only their declared type inventory.
    private readonly HashSet<string> _independentEntries = requestStarts.Concat(recurringStarts)
        .SelectMany(index => index.ActivityTypes).ToHashSet(StringComparer.Ordinal);

    public FlowchartStartEntryProvider() : this([], []) { }

    public string StructureKind => FlowchartActivity.StructureKind;

    public StructuralPreparation Prepare(ExecutableNode composite)
    {
        var source = Read(composite) ??
            throw new StructuralPreparationException(composite.ExecutableNodeId, "A Flowchart requires its compiled structure. Republish the workflow from source.");
        if (source.Variables.Count > 0)
            throw new StructuralPreparationException(composite.ExecutableNodeId, "The container declares its own variables, which this host does not map yet. Declare them on the workflow.");
        var connections = Connections(source);
        var targets = connections.Select(connection => connection.Target.NodeId).ToHashSet(StringComparer.Ordinal);
        var children = Children(composite);
        var direct = children.Where(child => !targets.Contains(child.ExecutableNodeId))
            .Select(child => child.ExecutableNodeId).ToArray();
        var start = source.StartNodeId;
        if (start is { Length: > 0 } && children.All(child => child.ExecutableNodeId != start))
            throw new StructuralPreparationException(composite.ExecutableNodeId,
                $"The start node '{start}' is not a child of the Flowchart. Choose one of its activities as the start.");
        if (start is { Length: > 0 } && targets.Contains(start) && direct.Length > 0)
            throw new StructuralPreparationException(composite.ExecutableNodeId,
                $"The start node '{start}' has an inbound connection while another activity has none, and this host would start at that one. Start at an activity no connection leads to.");

        var policies = new Dictionary<string, Graph.FlowchartNodeMetadata>(StringComparer.Ordinal);
        foreach (var (child, metadata) in source.NodeMetadata)
        {
            if (metadata.PolicyKind is not { Length: > 0 } policy) continue;
            if (policy is not (FlowchartPolicyKinds.Decision or FlowchartPolicyKinds.ParallelFork or FlowchartPolicyKinds.ParallelJoin or
                FlowchartPolicyKinds.InclusiveFork or FlowchartPolicyKinds.InclusiveJoin or FlowchartPolicyKinds.FirstWins or FlowchartPolicyKinds.Merge))
                throw new StructuralPreparationException(child,
                    $"The Flowchart policy '{policy}' does not run on this host. Choose a gateway this host runs, or none.");
            policies.Add(child, new Graph.FlowchartNodeMetadata(policy));
        }

        // Owning modules declare the independent roots that participate in static loop classification.
        var graphChildren = children.Select(child => new Kernel.Graph.FlowchartNode(child.ExecutableNodeId,
            !targets.Contains(child.ExecutableNodeId) && _independentEntries.Contains(child.ActivityType))).ToArray();
        var structure = new Graph.FlowchartStructure(connections, start, policies);
        var graph = Validated(composite, graphChildren, structure);
        return new StructuralPreparation(
            JsonSerializer.SerializeToElement(new FlowchartActivity.RuntimeGraph(graphChildren, structure), FlowchartActivity.CheckpointJson),
            direct, graph.SelectStartNode() is { } first ? [first.NodeId] : []);
    }

    // The engine refuses such a graph when a run reaches it. Publication tells the author before that.
    private static FlowchartGraph Validated(ExecutableNode composite, IReadOnlyList<Kernel.Graph.FlowchartNode> children, Graph.FlowchartStructure structure)
    {
        try
        {
            var graph = FlowchartGraph.From(children, structure);
            new FlowchartReachabilityAnalyzer().ValidateLoopJoins(graph);
            return graph;
        }
        catch (GraphException exception)
        {
            throw new StructuralPreparationException(composite.ExecutableNodeId, exception.Message);
        }
    }

    /// <exception cref="InvalidOperationException">The Flowchart's structure is malformed, so its entries cannot be read.</exception>
    public ExecutableNode? SelectStartChild(ExecutableNode composite, string triggerNodeId)
    {
        ArgumentNullException.ThrowIfNull(composite);
        ArgumentException.ThrowIfNullOrWhiteSpace(triggerNodeId);

        var children = Children(composite);
        try
        {
            var source = Read(composite) ?? new FlowchartStructure();
            var graph = FlowchartGraph.From([.. children.Select(child => new Kernel.Graph.FlowchartNode(child.ExecutableNodeId))],
                new(Connections(source), source.StartNodeId));
            var entry = graph.SelectTriggerStartChild(triggerNodeId);
            return entry is null ? null : children.Single(child => child.ExecutableNodeId == entry.NodeId);
        }
        catch (Exception exception) when (exception is GraphException or JsonException or ArgumentException)
        {
            throw new InvalidOperationException($"Flowchart '{composite.ExecutableNodeId}' has a malformed structure: {exception.Message}", exception);
        }
    }

    private static FlowchartStructure? Read(ExecutableNode composite) =>
        composite.Structure?.Payload.Deserialize<FlowchartStructure>(FlowchartActivity.CheckpointJson);

    private static IReadOnlyList<ExecutableNode> Children(ExecutableNode composite) =>
        composite.ChildSlots.SingleOrDefault(slot => slot.Name == FlowchartActivity.ActivitiesSlotName)?.Activities.ToArray() ?? [];

    private static Graph.FlowchartConnection[] Connections(FlowchartStructure source) =>
        [.. source.Connections.Select(connection => new Graph.FlowchartConnection(
            new(connection.Source.NodeId, connection.Source.Port), new(connection.Target.NodeId)))];
}
