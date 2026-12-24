using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Kernel.Graph;
using Kernel.Graph.Exceptions;
using Kernel.Graph.Internal;
using Kernel.Graph.Internal.Policies;
using Kernel.Graph.Models;

namespace Kernel.Native;

/// <summary>
/// A Flowchart on the graph engine (models/Graph, main's Flowchart engine): token flow with execution paths, iteration
/// keys, arrivals at joins and dead paths. The engine decides; this composite is its host: it schedules what the
/// engine asks for (the path and scope ride on the child's tag), hands each completion back, keeps the engine's state
/// as its private state, and cancels a child whose path the engine cancelled (a first-wins loser).
/// </summary>
public sealed class Flowchart : CompositeActivity, IPrototypeCompositeDefinition, IPrototypeGraphEntries
{
    void IPrototypeCompositeDefinition.Map(PrototypeCompositeDefinition context)
    {
        var node = context.Node;
        var structure = context.ReadStructure<PrototypeFlowchartStructure>("Flowchart", "elsa.flowchart.structure", "1.0.0");
        if (structure.Variables is { Count: > 0 })
            throw context.Refuse("The container declares its own variables, which this host does not map yet. Declare them on the workflow.");

        var connections = (structure.Connections ?? []).Select(connection => new Connection(
            connection.Source.NodeId, connection.Target.NodeId,
            string.IsNullOrWhiteSpace(connection.Source.Port) ? "Done" : connection.Source.Port.Trim())).ToList();
        var order = context.Children("Flowchart.Activities").ToList();
        if (structure.StartNodeId is { Length: > 0 } start)
        {
            if (!order.Remove(start))
                throw context.Refuse($"The start node '{start}' is not a child of the Flowchart. Choose one of its activities as the start.");
            var targets = connections.Select(connection => connection.Target).ToHashSet(StringComparer.Ordinal);
            if (targets.Contains(start) && order.Any(child => !targets.Contains(child)))
                throw context.Refuse($"The start node '{start}' has an inbound connection while another activity has none, and this host would start at that one. Start at an activity no connection leads to.");
            order.Insert(0, start);
        }

        foreach (var child in order) context.Place(child);
        node.Connections.AddRange(connections);
        foreach (var (child, metadata) in structure.NodeMetadata ?? new Dictionary<string, PrototypeFlowchartNode>())
        {
            if (metadata.PolicyKind is not { Length: > 0 } policy) continue;
            node.Gateways[child] = policy.Trim() switch
            {
                "decision" => Gateway.Decision,
                "parallelFork" => Gateway.ParallelFork,
                "parallelJoin" => Gateway.ParallelJoin,
                "inclusiveFork" => Gateway.InclusiveFork,
                "inclusiveJoin" => Gateway.InclusiveJoin,
                "firstWins" => Gateway.FirstWins,
                "merge" => Gateway.Merge,
                var other => throw context.Refuse($"The Flowchart policy '{other}' does not run on this host. Choose a gateway this host runs, or none.", child)
            };
        }
    }

    IEnumerable<Node> IPrototypeGraphEntries.DirectStarts(Node node, bool events)
    {
        try { _ = GraphOf(node); }
        catch (Exception refused) when (refused is FlowchartExecutionException or ArgumentException) { return []; }
        return node.Children.Where(child => events ? IsEventEntry(node, child) : IsEntry(node, child));
    }

    IEnumerable<Node> IPrototypeGraphEntries.ScheduledEntries(Node node) =>
        node.Children.Where(child => !node.Connections.Any(connection => connection.Target == child.Id));

    Node? IPrototypeGraphEntries.ScheduledStartPath(Node node)
    {
        FlowchartNode? entry;
        try { entry = GraphOf(node).SelectStartNode(); }
        catch (Exception refused) when (refused is FlowchartExecutionException or ArgumentException) { return null; }
        return entry is null ? null : node.Children.FirstOrDefault(child => child.Id == entry.NodeId);
    }

    private sealed record PrototypeFlowchartStructure(IReadOnlyList<PrototypeConnection>? Connections, string? StartNodeId,
        IReadOnlyDictionary<string, PrototypeFlowchartNode>? NodeMetadata, IReadOnlyList<JsonElement>? Variables);
    private sealed record PrototypeConnection(PrototypeEndpoint Source, PrototypeEndpoint Target);
    private sealed record PrototypeEndpoint(string NodeId, string? Port);
    private sealed record PrototypeFlowchartNode(string? PolicyKind);

    private static readonly ConditionalWeakTable<Node, FlowchartGraph> Graphs = new();
    private static readonly ConcurrentDictionary<FlowchartFlaws, FlowchartExecutionEngine> Engines = new();

    // The engine's state is rewritten at every commit of the instance, so it is kept compact: defaults (nulls, zeros,
    // Active) are not written; reading them back gives the same records.
    private static readonly JsonSerializerOptions Compact = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    // A run started by a trigger that is a child of this Flowchart begins there (main's SelectEntryNode), so that the
    // trigger is delivered; otherwise at the start node.
    protected internal override void Execute(CompositeContext context) =>
        Step(context, null, new(StringComparer.Ordinal), (engine, run) => engine.Start(GraphOf(context.Node), run), context.PendingTrigger);

    protected internal override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var (path, scope, _, _) = Decode(child.Tag);
        if (!TryReadState(context, out var before, out var firings)) return;
        Step(context, before, firings, (engine, run) => engine.OnChildCompleted(GraphOf(context.Node), run, before,
            new FlowchartChildCompletion(child.Node, child.Frame, child.Selection, path, scope, SelectsNone: child.Selection.Count == 0)), source: child);
    }

    // The engine faults the Flowchart when a child faults (main, #308); the fault the instance carries is the child's
    // own, as the other native composites pass it on, not the engine's generic flowchart.child.faulted.
    protected internal override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        if (!TryReadState(context, out var before, out var firings)) return;
        Step(context, before, firings, (engine, run) => engine.OnChildFaulted(GraphOf(context.Node), run, before, child.Node), fault: child.Fault);
    }

    /// <summary>
    /// The frame's state before this callback: the engine's state and this host's own join firing counts (round 5 C),
    /// committed together; corrupt state faults the Flowchart.
    /// </summary>
    private static bool TryReadState(CompositeContext context, out FlowchartExecutionState? state, out Dictionary<string, int> firings)
    {
        firings = new(StringComparer.Ordinal);
        try
        {
            var node = context.ReadState<JsonNode>();
            state = ReadEngineState(node);
            firings = ReadFirings(node);
            return true;
        }
        catch (JsonException exception)
        {
            context.Fault(new ActivityFault("flowchart.invalid", exception.Message));
            state = null;
            return false;
        }
    }

    private static void Step(CompositeContext context, FlowchartExecutionState? before, Dictionary<string, int> firings, Func<FlowchartExecutionEngine, FlowchartRun, FlowchartStep> call, string? trigger = null, ActivityFault? fault = null, ChildCompleted? source = null)
    {
        FlowchartStep step;
        try
        {
            step = call(EngineFor(context), new FlowchartRun(context.FrameId, trigger));
        }
        catch (Exception exception) when (exception is FlowchartExecutionException or InvalidOperationException or JsonException)
        {
            context.Fault(new ActivityFault("flowchart.invalid", exception.Message));
            return;
        }

        foreach (var entry in Trace(context.FrameId, context.Node.Id, before, step)) context.Record(entry);
        if (context.Flawed(NativeFlaw.TurnLocalJoinOrdinal)) firings = new(StringComparer.Ordinal);   // MUTATION: the count restarts every turn and is never committed
        var scheduling = new List<(Node Child, string Tag)>();
        foreach (var scheduled in step.Scheduled)
        {
            // A join fires once per scheduling id the engine gives the firing (the releasing completion, or the producer
            // of the first live arrival when a waiting join is released) in its round: behind a merge it may fire once
            // per token, so the round alone is not unique. A merge continues on every arrival and records no join.
            // A join is a node with several inbound connections, whatever the engine calls the firing (one released by
            // the graph going quiet consumes a single arrival and is a "continuation").
            if (scheduled.SchedulingCause is "join" or "continuation" && context.Node.Gateways.GetValueOrDefault(scheduled.NodeId) != Gateway.Merge
                && context.Node.Connections.Count(c => c.Target == scheduled.NodeId) > 1)     // as the engine counts them
                context.RecordJoin($"{scheduled.NodeId}:{scheduled.IterationKey ?? "-"}:{scheduled.SchedulingActivityExecutionId}");
            scheduling.Add((context.Children.First(c => c.Id == scheduled.NodeId), Encode(scheduled.ExecutionPathId, scheduled.ExecutionScopeId, scheduled.IterationKey, Token(context, scheduled, source, firings))));
        }
        // Diagnostics are main's audit trail and the engine never reads them back; here the journal is the trail, so
        // they are not kept in the instance's state (the rest is the state main stages). The join firing counts ride
        // beside the engine's state when there are any; a Flowchart without a join keeps the engine's state alone.
        var engine = JsonSerializer.SerializeToNode(step.State with { Diagnostics = [] }, Compact);
        context.SetState(firings.Count == 0 || context.Flawed(NativeFlaw.TurnLocalJoinOrdinal) ? engine : new JsonObject { ["engine"] = engine, ["firings"] = new JsonObject(firings.Select(f => KeyValuePair.Create(f.Key, (JsonNode?)f.Value))) });
        foreach (var (child, tag) in scheduling) context.Schedule(child, tag);
        switch (step.Kind)
        {
            case FlowchartStepKind.Complete:
                context.Complete(step.Outcome ?? FlowchartOutcomes.Done);
                return;
            case FlowchartStepKind.Fault:
                context.Fault(fault ?? new ActivityFault(step.Fault!.Code, step.Fault.Message));
                return;
        }

        // A child whose path the engine no longer counts as active (a first-wins loser) is cancelled: no path outlives
        // its cancelled scope. Main lets the loser run on and ignores its completion.
        var active = step.State.ActiveChildren.Select(c => c.ExecutionPathId).ToHashSet(StringComparer.Ordinal);
        foreach (var (frame, tag) in context.RunningWithTags)
            if (!active.Contains(Decode(tag).Path ?? "")) context.Cancel(frame);
    }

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

    private static FlowchartExecutionEngine EngineFor(CompositeContext context)
    {
        var flaws = FlowchartFlaws.None;
        if (context.Flawed(NativeFlaw.NoDeadPaths)) flaws |= FlowchartFlaws.NoDeadPaths;
        if (context.Flawed(NativeFlaw.NoRoundReset)) flaws |= FlowchartFlaws.NoRoundReset;
        if (context.Flawed(NativeFlaw.DeadPathRunsNode)) flaws |= FlowchartFlaws.DeadPathRunsNode;
        if (context.Flawed(NativeFlaw.CancelLeavesPaths)) flaws |= FlowchartFlaws.CancelLeavesPaths;
        return Engines.GetOrAdd(flaws, static f => FlowchartEngines.Create(new FlowchartOptions { Flaws = f }));
    }

    /// <summary>The engine's state as a Flowchart frame keeps it (for the simulation's checks too): alone, or beside the host's join firing counts.</summary>
    public static FlowchartExecutionState? ReadEngineState(JsonNode? state) =>
        (state is JsonObject o && o.ContainsKey("engine") ? o["engine"] : state)?.Deserialize<FlowchartExecutionState>(Compact);

    /// <summary>How often each join has fired in each round (<c>node|round</c>), from the frame's committed state (round 5 C).</summary>
    private static Dictionary<string, int> ReadFirings(JsonNode? state) =>
        state is JsonObject o && o["firings"] is JsonObject firings
            ? firings.ToDictionary(f => f.Key, f => f.Value!.GetValue<int>(), StringComparer.Ordinal)
            : new(StringComparer.Ordinal);

    /// <summary>The path a child of a Flowchart frame runs on, from its tag.</summary>
    public static string? PathOf(string? tag) => Decode(tag).Path;

    public static FlowchartGraph GraphOf(Node node) => Graphs.GetValue(node, static n => FlowchartGraph.From(
        [.. n.Children.Select(child => new FlowchartNode(child.Id, IsTrigger: IsEntry(n, child)))],
        new FlowchartStructure(
            [.. n.Connections.Select(c => new FlowchartConnection(new FlowchartEndpoint(c.Source, c.Outcome), new FlowchartEndpoint(c.Target)))],
            nodeMetadata: n.Gateways.ToDictionary(g => g.Key, g => new FlowchartNodeMetadata(KindOf(g.Value)), StringComparer.Ordinal))));

    /// <summary>
    /// The existing HTTP and schedule roots used to classify loops. Event discovery is separate so a workflow
    /// starting elsewhere, including one resumed from an older checkpoint, keeps its original loop boundaries.
    /// </summary>
    internal static bool IsEntry(Node flowchart, Node child) =>
        (child.Type == typeof(HttpEndpoint) || child.Type == typeof(Timer) || child.Type == typeof(Cron)) &&
        !flowchart.Connections.Any(connection => connection.Target == child.Id);

    internal static bool IsEventEntry(Node flowchart, Node child) =>
        child.Type == typeof(Event) && NativeStartTriggers.CanStart(child) &&
        !flowchart.Connections.Any(connection => connection.Target == child.Id);

    private static string KindOf(Gateway gateway) => gateway switch
    {
        Gateway.Decision => FlowchartPolicyKinds.Decision,
        Gateway.ParallelFork => FlowchartPolicyKinds.ParallelFork,
        Gateway.ParallelJoin => FlowchartPolicyKinds.ParallelJoin,
        Gateway.InclusiveFork => FlowchartPolicyKinds.InclusiveFork,
        Gateway.InclusiveJoin => FlowchartPolicyKinds.InclusiveJoin,
        Gateway.FirstWins => FlowchartPolicyKinds.FirstWins,
        Gateway.Merge => FlowchartPolicyKinds.Merge,
        _ => throw new ArgumentOutOfRangeException(nameof(gateway), gateway, null),
    };

    /// <summary>
    /// The child's iteration for the effect key (round 5 C): the engine's iteration key of the round it was scheduled in
    /// (<c>head:2</c>: the loop head and the round, from the engine's committed state) and the token it rides
    /// (<see cref="Token"/>), both carried on the tag. A node outside a loop, not forward of a merge and not a join has
    /// none: it fires once per instance.
    /// </summary>
    protected internal override string? IterationOf(JsonNode? state, string? childTag, IReadOnlyDictionary<string, JsonNode?>? childScope, string? childLexicalScope)
    {
        var (_, _, round, token) = Decode(childTag);
        return round is null && token is null ? null : (round?.Replace(':', '-') ?? "") + (token ?? "");
    }

    /// <summary>
    /// What tells two firings of one node in one round apart (the owner's decision of 16 November: the node plus its
    /// iteration numbers, which replay cannot reorder, and different activations always get different keys), from
    /// committed facts only. A node with one inbound connection fires once per token: it inherits the token of the
    /// completing child that reached it, and a Merge appends <c>^merge-source</c> (each arrival identified by its source).
    /// A join (several inbound connections, not a Merge) fires once per round unless it lies forward of a merge, where
    /// it fires once per token under whichever arrival releases it; it gets its firing ordinal in the round from this
    /// host's committed count, <c>^join#n</c>: the nth firing is the nth in the lost turn and in its replay, whatever
    /// arrivals made it up. Nodes after the join inherit that token. A new round starts afresh. The engine's path ids are
    /// not used: they are minted in mutation order.
    /// </summary>
    private static string? Token(CompositeContext context, FlowchartScheduledNode scheduled, ChildCompleted? source, Dictionary<string, int> firings)
    {
        if (context.Node.Gateways.GetValueOrDefault(scheduled.NodeId) != Gateway.Merge && context.Node.Connections.Count(c => c.Target == scheduled.NodeId) > 1)
        {
            var round = $"{scheduled.NodeId}|{scheduled.IterationKey ?? "-"}";
            var ordinal = firings[round] = firings.GetValueOrDefault(round) + 1;
            return $"^{scheduled.NodeId}#{ordinal}";
        }
        if (source is null) return null;
        var (_, _, sourceRound, token) = Decode(source.Tag);
        var inherited = sourceRound == scheduled.IterationKey ? token : null;
        return context.Node.Gateways.GetValueOrDefault(scheduled.NodeId) == Gateway.Merge ? $"{inherited}^{scheduled.NodeId}-{source.Node}" : inherited;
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
