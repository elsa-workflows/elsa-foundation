using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Graph;
using Elsa.Workflows.Runtime.Graph.Exceptions;
using Elsa.Workflows.Runtime.Graph.Internal;
using Elsa.Workflows.Runtime.Graph.Internal.Policies;
using Elsa.Workflows.Runtime.Graph.Models;
using Engine = Elsa.Workflows.Runtime.Graph.Internal.FlowchartExecutionEngine;

namespace Elsa.Activities.Flowchart.Activities;

/// <summary>
/// Graph-structured composite. Schedules nodes by following outbound connections as children complete, with
/// implicit and parallel joins that wait for every inbound branch to arrive before the reconverged node runs.
/// The routing decisions are the graph engine's (<c>Elsa.Workflows.Runtime.Graph</c>).
/// </summary>
/// <remarks>
/// A faulted inbound branch can never produce the completion a join waits for, so <see cref="OnChildFaulted"/> faults
/// the Flowchart instead of leaving it running (#308).
/// </remarks>
[Activity("Elsa.Flowchart", Icon = "Workflow")]
[ActivityStructure(StructureKind, StructureSchemaVersion, Mode = "flowchart", SupportsScopedVariables = true)]
[ActivityChildSlot(ActivitiesSlotName, "activities", "Activities", ActivityChildSlotCardinalities.Many)]
[ActivityOutcome(ActivityOutcomes.Done)]
[ActivityOutcome(ActivityOutcomes.Break)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class Flowchart : CompositeActivity
{
    public const string ActivitiesSlotName = "Flowchart.Activities";
    public const string StructureKind = "elsa.flowchart.structure";
    public const string StructureSchemaVersion = "1.0.0";

    private static readonly ConcurrentDictionary<FlowchartFlaws, Engine> Engines = new();
    internal static readonly JsonSerializerOptions CheckpointJson = new(JsonBaseline.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    public override void Execute(CompositeContext context) =>
        Step(context, null, new(StringComparer.Ordinal),
            (engine, graph, run) => engine.Start(graph, run), context.StartAt);

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        if (!TryReadCheckpoint(context, out var before, out var firings)) return;
        var (path, scope, _, _) = Decode(child.Tag);
        var selected = child.Outcomes ?? [child.Outcome];
        Step(context, before, firings, (engine, graph, run) => engine.OnChildCompleted(graph, run, before,
            new FlowchartChildCompletion(child.Child, child.Activation, selected, path, scope, SelectsNone: selected.Count == 0)),
            source: child);
    }

    public override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        if (!TryReadCheckpoint(context, out var before, out var firings)) return;
        Step(context, before, firings,
            (engine, graph, run) => engine.OnChildFaulted(graph, run, before, child.Child), fault: child.Fault);
    }

    public override string? IterationOf(JsonElement? state, ChildActivation child)
    {
        var (_, _, round, token) = Decode(child.Tag);
        return round is null && token is null ? null : (round?.Replace(':', '-') ?? "") + (token ?? "");
    }

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child)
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

    private static bool TryReadCheckpoint(CompositeContext context, out FlowchartExecutionState? state,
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
            context.Fault(new ActivityFault("flowchart.invalid", exception.Message));
            state = null;
            firings = new(StringComparer.Ordinal);
            return false;
        }
    }

    private static void Step(CompositeContext context, FlowchartExecutionState? before, Dictionary<string, int> firings,
        Func<Engine, FlowchartGraph, FlowchartRun, FlowchartStep> callback,
        string? start = null, ActivityFault? fault = null, ChildCompleted? source = null)
    {
        FlowchartStep step;
        RuntimeGraph material;
        var mutation = context as IFlowchartMutation;
        try
        {
            material = context.Structure<RuntimeGraph>() ?? throw new InvalidOperationException("The compiled graph is missing.");
            var graph = FlowchartGraph.From(material.Children, material.Structure);
            var flaws = (FlowchartFlaws)(mutation?.GraphFlaws ?? 0);
            var engine = Engines.GetOrAdd(flaws, static value => FlowchartEngines.Create(new FlowchartOptions { Flaws = value }));
            step = callback(engine, graph, new FlowchartRun(context.ActivationId, start));
        }
        catch (Exception exception) when (exception is FlowchartExecutionException or InvalidOperationException or JsonException)
        {
            context.Fault(new ActivityFault("flowchart.invalid", exception.Message));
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
                context.Fault(fault ?? new ActivityFault(step.Fault!.Code, step.Fault.Message));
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

    private static string? Token(FlowchartStructure graph, FlowchartScheduledNode scheduled, ChildCompleted? source,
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

    internal sealed record RuntimeGraph(IReadOnlyList<FlowchartNode> Children, FlowchartStructure Structure);

    /// <summary>
    /// The graph engine's journal entries for one step, what the simulation's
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
