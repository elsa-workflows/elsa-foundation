extern alias ActivityContracts;

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Kernel.Graph;
using Kernel.Graph.Exceptions;
using Kernel.Graph.Internal;
using Kernel.Graph.Internal.Policies;
using Kernel.Graph.Models;
using ActivityApi = ActivityContracts::Elsa.Activities;
using Engine = Kernel.Graph.Internal.FlowchartExecutionEngine;
using CompiledStructure = Elsa.Activities.Flowchart.Models.FlowchartStructure;

namespace Elsa.Activities.Flowchart.Activities;

public sealed partial class Flowchart
{
    private static readonly ConcurrentDictionary<FlowchartFlaws, Engine> Engines = new();
    private static readonly JsonSerializerOptions CheckpointJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    internal static StructuralPreparation PrepareKernel(ExecutableNode node, IReadOnlySet<string> independentEntries)
    {
        var source = node.Structure?.Payload.Deserialize<CompiledStructure>(CheckpointJson) ??
            throw new StructuralPreparationException(node.ExecutableNodeId, "A Flowchart requires its compiled structure. Republish the workflow from source.");
        if (source.Variables.Count > 0)
            throw new StructuralPreparationException(node.ExecutableNodeId, "The container declares its own variables, which this host does not map yet. Declare them on the workflow.");
        var connections = source.Connections.Select(connection => new FlowchartConnection(
            new FlowchartEndpoint(connection.Source.NodeId,
                string.IsNullOrWhiteSpace(connection.Source.Port) ? "Done" : connection.Source.Port.Trim()),
            new FlowchartEndpoint(connection.Target.NodeId))).ToArray();
        var targets = connections.Select(connection => connection.Target.NodeId).ToHashSet(StringComparer.Ordinal);
        var children = node.ChildSlots.SingleOrDefault(slot => slot.Name == ActivitiesSlotName)?.Activities ?? [];
        var direct = children.Where(child => !targets.Contains(child.ExecutableNodeId))
            .Select(child => child.ExecutableNodeId).ToArray();
        var start = source.StartNodeId;
        if (start is { Length: > 0 } && children.All(child => child.ExecutableNodeId != start))
            throw new StructuralPreparationException(node.ExecutableNodeId,
                $"The start node '{start}' is not a child of the Flowchart. Choose one of its activities as the start.");
        if (start is { Length: > 0 } && targets.Contains(start) && direct.Length > 0)
            throw new StructuralPreparationException(node.ExecutableNodeId,
                $"The start node '{start}' has an inbound connection while another activity has none, and this host would start at that one. Start at an activity no connection leads to.");

        var policies = new Dictionary<string, FlowchartNodeMetadata>(StringComparer.Ordinal);
        foreach (var (child, metadata) in source.NodeMetadata)
        {
            if (metadata.PolicyKind is not { Length: > 0 } policy) continue;
            if (policy is not (FlowchartPolicyKinds.Decision or FlowchartPolicyKinds.ParallelFork or FlowchartPolicyKinds.ParallelJoin or
                FlowchartPolicyKinds.InclusiveFork or FlowchartPolicyKinds.InclusiveJoin or FlowchartPolicyKinds.FirstWins or FlowchartPolicyKinds.Merge))
                throw new StructuralPreparationException(child,
                    $"The Flowchart policy '{policy}' does not run on this host. Choose a gateway this host runs, or none.");
            policies.Add(child, new FlowchartNodeMetadata(policy));
        }

        // Owning modules declare the independent roots that participate in static loop classification.
        var graphChildren = children.Select(child => new FlowchartNode(child.ExecutableNodeId,
            !targets.Contains(child.ExecutableNodeId) && independentEntries.Contains(child.ActivityType))).ToArray();
        var structure = new FlowchartStructure(connections, start, policies);
        var graph = Kernel.Graph.Internal.FlowchartGraph.From(graphChildren, structure);
        return new StructuralPreparation(
            JsonSerializer.SerializeToElement(new RuntimeGraph(graphChildren, structure), CheckpointJson),
            direct, graph.SelectStartNode() is { } first ? [first.NodeId] : []);
    }

    public override JsonElement MigrateState(int fromVersion, JsonElement state) =>
        fromVersion == 0 ? state : base.MigrateState(fromVersion, state);

    public override void Execute(ActivityApi.CompositeContext context) =>
        Step(context, null, new(StringComparer.Ordinal),
            (engine, graph, run) => engine.Start(graph, run), context.StartAt);

    public override void OnChildCompleted(ActivityApi.CompositeContext context, ActivityApi.ChildCompleted child)
    {
        if (!TryReadCheckpoint(context, out var before, out var firings)) return;
        var (path, scope, _, _) = Decode(child.Tag);
        var selected = child.Outcomes ?? [child.Outcome];
        Step(context, before, firings, (engine, graph, run) => engine.OnChildCompleted(graph, run, before,
            new FlowchartChildCompletion(child.Child, child.Activation, selected, path, scope, SelectsNone: selected.Count == 0)),
            source: child);
    }

    public override void OnChildFaulted(ActivityApi.CompositeContext context, ActivityApi.ChildFaulted child)
    {
        if (!TryReadCheckpoint(context, out var before, out var firings)) return;
        Step(context, before, firings,
            (engine, graph, run) => engine.OnChildFaulted(graph, run, before, child.Child), fault: child.Fault);
    }

    public override string? IterationOf(JsonElement? state, ActivityApi.ChildActivation child)
    {
        var (_, _, round, token) = Decode(child.Tag);
        return round is null && token is null ? null : (round?.Replace(':', '-') ?? "") + (token ?? "");
    }

    public override JsonElement? PrepareRetry(JsonElement? state, ActivityApi.ChildActivation child)
    {
        var (pathId, scopeId, iteration, _) = Decode(child.Tag);
        if (state is not { ValueKind: JsonValueKind.Object } stored || string.IsNullOrEmpty(pathId) ||
            string.IsNullOrEmpty(scopeId) || child.Variables.Count != 0)
            return null;

        var engine = stored.TryGetProperty("engine", out var wrapped) ? wrapped : stored;
        if (engine.ValueKind != JsonValueKind.Object || engine.Deserialize<FlowchartExecutionState>(CheckpointJson) is not { } checkpoint)
            return null;

        var paths = checkpoint.ExecutionPaths.Where(path => path.ExecutionPathId == pathId).Take(2).ToArray();
        if (paths is not [{ Status: ExecutionPathStatus.Active } path] || path.CurrentNodeId != child.Child ||
            path.ExecutionScopeId != scopeId || path.IterationKey != iteration)
            return null;

        var scopes = checkpoint.Scopes.Where(scope => scope.ExecutionScopeId == scopeId).Take(2).ToArray();
        var active = checkpoint.ActiveChildren.Where(activation => activation.ExecutionPathId == pathId).Take(2).ToArray();
        // Native owns the exact failed frame and copies its tag. The graph keeps its existing path and arrivals.
        return scopes is [{ Status: ExecutionScopeStatus.Active }] &&
            active is [{ ChildActivityExecutionId: null } pending] && pending.NodeId == child.Child &&
            pending.ExecutionScopeId == scopeId ? state : null;
    }

    private static bool TryReadCheckpoint(ActivityApi.CompositeContext context, out FlowchartExecutionState? state,
        out Dictionary<string, int> firings)
    {
        try
        {
            var stored = context.GetState<JsonObject>();
            var engine = stored is not null && stored.ContainsKey("engine") ? stored["engine"] : stored;
            state = engine?.Deserialize<FlowchartExecutionState>(CheckpointJson);
            firings = stored?["firings"]?.Deserialize<Dictionary<string, int>>(CheckpointJson) ?? new(StringComparer.Ordinal);
            return true;
        }
        catch (JsonException exception)
        {
            context.Fault(new ActivityApi.ActivityFault("flowchart.invalid", exception.Message));
            state = null;
            firings = new(StringComparer.Ordinal);
            return false;
        }
    }

    private static void Step(ActivityApi.CompositeContext context, FlowchartExecutionState? before, Dictionary<string, int> firings,
        Func<Engine, Kernel.Graph.Internal.FlowchartGraph, FlowchartRun, FlowchartStep> callback,
        string? start = null, ActivityApi.ActivityFault? fault = null, ActivityApi.ChildCompleted? source = null)
    {
        FlowchartStep step;
        RuntimeGraph material;
        var mutation = context as ActivityApi.IFlowchartMutation;
        try
        {
            material = context.Structure<RuntimeGraph>() ?? throw new InvalidOperationException("The compiled graph is missing.");
            var graph = Kernel.Graph.Internal.FlowchartGraph.From(material.Children, material.Structure);
            var flaws = (FlowchartFlaws)(mutation?.GraphFlaws ?? 0);
            var engine = Engines.GetOrAdd(flaws, static value => FlowchartEngines.Create(new Kernel.Graph.FlowchartOptions { Flaws = value }));
            step = callback(engine, graph, new FlowchartRun(context.ActivationId, start));
        }
        catch (Exception exception) when (exception is Kernel.Graph.Exceptions.FlowchartExecutionException or InvalidOperationException or JsonException)
        {
            context.Fault(new ActivityApi.ActivityFault("flowchart.invalid", exception.Message));
            return;
        }

        foreach (var entry in Trace(context.ActivationId, context.ActivityId, before, step))
            context.Record(JsonSerializer.SerializeToElement(entry));
        var turnLocalOrdinals = mutation?.TurnLocalJoinOrdinal == true;
        if (turnLocalOrdinals) firings = new(StringComparer.Ordinal);
        var scheduling = new List<(string Child, string Tag)>();
        foreach (var scheduled in step.Scheduled)
        {
            var join = IsJoin(material.Structure, scheduled.NodeId);
            if (join && scheduled.SchedulingCause is "join" or "continuation")
                context.Record(JsonSerializer.SerializeToElement(
                    $"j:{context.ActivationId}:{scheduled.NodeId}:{scheduled.IterationKey ?? "-"}:{scheduled.SchedulingActivityExecutionId}"));
            scheduling.Add((scheduled.NodeId, Encode(scheduled.ExecutionPathId, scheduled.ExecutionScopeId,
                scheduled.IterationKey, Token(material.Structure, scheduled, source, firings, join))));
        }

        var checkpoint = JsonSerializer.SerializeToNode(step.State with { Diagnostics = [] }, CheckpointJson);
        context.SetState(firings.Count == 0 || turnLocalOrdinals ? checkpoint : new JsonObject
        {
            ["engine"] = checkpoint,
            ["firings"] = JsonSerializer.SerializeToNode(firings, CheckpointJson)
        });
        foreach (var (child, tag) in scheduling) context.Schedule(child, tag);
        switch (step.Kind)
        {
            case FlowchartStepKind.Complete:
                context.Complete(step.Outcome ?? FlowchartOutcomes.Done);
                return;
            case FlowchartStepKind.Fault:
                context.Fault(fault ?? new ActivityApi.ActivityFault(step.Fault!.Code, step.Fault.Message));
                return;
        }

        var active = step.State.ActiveChildren.Select(child => child.ExecutionPathId).ToHashSet(StringComparer.Ordinal);
        foreach (var child in context.Running)
            if (!active.Contains(Decode(child.Tag).Path ?? "")) context.Cancel(child.Activation);
    }

    private static bool IsJoin(FlowchartStructure graph, string child) =>
        !IsMerge(graph, child) && graph.Connections.Count(connection => connection.Target.NodeId == child) > 1;

    private static bool IsMerge(FlowchartStructure graph, string child) =>
        graph.NodeMetadata.GetValueOrDefault(child)?.PolicyKind == FlowchartPolicyKinds.Merge;

    private static string? Token(FlowchartStructure graph, FlowchartScheduledNode scheduled, ActivityApi.ChildCompleted? source,
        Dictionary<string, int> firings, bool join)
    {
        if (join)
        {
            var round = $"{scheduled.NodeId}|{scheduled.IterationKey ?? "-"}";
            var ordinal = firings[round] = firings.GetValueOrDefault(round) + 1;
            return $"^{scheduled.NodeId}#{ordinal}";
        }
        if (source is null) return null;
        var (_, _, sourceRound, token) = Decode(source.Tag);
        var inherited = sourceRound == scheduled.IterationKey ? token : null;
        return IsMerge(graph, scheduled.NodeId) ? $"{inherited}^{scheduled.NodeId}-{source.Child}" : inherited;
    }

    private sealed record RuntimeGraph(IReadOnlyList<FlowchartNode> Children, FlowchartStructure Structure);

    /// <summary>
    /// The graph engine's journal entries for one step (DESIGN.md: each engine writes its own), what the simulation's
    /// graph checks read: the paths this step cancelled (<c>g|x</c>), every node scheduled by a join or a continuation
    /// with the sources of the arrivals it consumed, live and dead (<c>g|f</c>), and a completion with the paths still
    /// live (<c>g|c</c>). They ride in the turn's commit, so they cost no database call.
    /// </summary>
    private static IEnumerable<string> Trace(string frame, string flow, FlowchartExecutionState? before, FlowchartStep step)
    {
        var live = step.Live;
        var wasCancelled = before?.ExecutionPaths.Where(p => p.Status == ExecutionPathStatus.Canceled).Select(p => p.ExecutionPathId).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var path in live.ExecutionPaths.Where(p => p.Status == ExecutionPathStatus.Canceled && !wasCancelled.Contains(p.ExecutionPathId)))
            yield return $"g|x|{frame}|{flow}|{path.CurrentNodeId}|{path.IterationKey ?? "-"}";

        // An arrival's own status says Consumed once a node took it; whether it was dead is in the state before (a
        // dead arrival carried over) or in this step's diagnostic for the dead path it rode on.
        var beforeArrivals = before?.Arrivals.ToDictionary(a => a.ArrivalId, StringComparer.Ordinal) ?? [];
        var deadPaths = live.Diagnostics.Where(d => d.Kind == FlowchartDiagnosticKind.DeadPath && d.ExecutionPathId is not null).Select(d => d.ExecutionPathId!).ToHashSet(StringComparer.Ordinal);
        var consumed = live.Arrivals
            .Where(a => a.Status == FlowchartArrivalStatus.Consumed && beforeArrivals.GetValueOrDefault(a.ArrivalId)?.Status != FlowchartArrivalStatus.Consumed)
            .Select(a => (Arrival: a, Dead: beforeArrivals.GetValueOrDefault(a.ArrivalId)?.Status == FlowchartArrivalStatus.Dead || deadPaths.Contains(a.ExecutionPathId)))
            .ToList();
        foreach (var scheduled in step.Scheduled.Where(s => s.SchedulingCause is "join" or "continuation"))
        {
            var taken = consumed.Where(c => c.Arrival.TargetNodeId == scheduled.NodeId && c.Arrival.ExecutionScopeId == scheduled.ExecutionScopeId && c.Arrival.IterationKey == scheduled.IterationKey).ToList();
            yield return $"g|f|{frame}|{flow}|{scheduled.NodeId}|{scheduled.IterationKey ?? "-"}|{string.Join(",", taken.Where(t => !t.Dead).Select(t => t.Arrival.SourceNodeId))}|{string.Join(",", taken.Where(t => t.Dead).Select(t => t.Arrival.SourceNodeId))}";
        }
        if (step.Kind == FlowchartStepKind.Complete)
            yield return $"g|c|{frame}|{flow}|{live.ExecutionPaths.Count(p => p.Status is ExecutionPathStatus.Active or ExecutionPathStatus.Waiting)}";
    }

    private static string Encode(string path, string scope, string? iteration, string? token) =>
        iteration is null && token is null ? path + "|" + scope : path + "|" + scope + "|" + iteration + "|" + token;

    private static (string? Path, string? Scope, string? Iteration, string? Token) Decode(string? tag) => tag?.Split('|') switch
    {
        [var path, var scope] => (path, scope, null, null),
        [var path, var scope, var iteration] => (path, scope, iteration is "" ? null : iteration, null),
        [var path, var scope, var iteration, var token] => (path, scope, iteration is "" ? null : iteration, token is "" ? null : token),
        _ => (null, null, null, null),
    };
}
