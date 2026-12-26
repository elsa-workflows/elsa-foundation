using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Testing;
using Elsa.Serialization.Core;
using Elsa.Workflows.Engine.Hosting.TestSupport;
using Elsa.Workflows.Runtime.Graph;
using Elsa.Workflows.Runtime.Graph.Internal;
using Elsa.Workflows.Runtime.Graph.Models;
using Elsa.Activities;

namespace Elsa.Workflows.Engine.Model;

/// <summary>Runs the shipped containers for the engine's checks, with the defects that <see cref="NativeOptions"/> asks for.</summary>
internal static class ContainerFixtures
{
    internal static INativeHostedComposites Run(NativeOptions options) => Compiled.Containers((native, context) =>
    {
        context = new AuthoredNames(native, context);
        if (options.Flaws.HasFlag(NativeFlaw.JoinWithoutGuard)) context = CompositeMutations.RepeatJoin(context, native.NotifyWithoutEnding);
        var graph = FlowchartFlaws.None;
        if (options.Flaws.HasFlag(NativeFlaw.NoDeadPaths)) graph |= FlowchartFlaws.NoDeadPaths;
        if (options.Flaws.HasFlag(NativeFlaw.NoRoundReset)) graph |= FlowchartFlaws.NoRoundReset;
        if (options.Flaws.HasFlag(NativeFlaw.DeadPathRunsNode)) graph |= FlowchartFlaws.DeadPathRunsNode;
        if (options.Flaws.HasFlag(NativeFlaw.CancelLeavesPaths)) graph |= FlowchartFlaws.CancelLeavesPaths;
        var turnLocal = options.Flaws.HasFlag(NativeFlaw.TurnLocalJoinOrdinal);
        return graph == FlowchartFlaws.None && !turnLocal ? context : CompositeMutations.MutateFlowchart(context, (int)graph, turnLocal);
    });

    /// <summary>
    /// Declares a loop's variables under the names that authors write, which the bindings of the checks read. A host keeps
    /// them under a name of its own, and publication resolves the author's name to it.
    /// </summary>
    private sealed class AuthoredNames(CompositeContext native, Elsa.Activities.CompositeContext context) : Elsa.Activities.CompositeContext
    {
        public override void Schedule(string child, string? tag = null, IReadOnlyDictionary<string, JsonElement>? variables = null)
        {
            if (variables is null) context.Schedule(child, tag);
            else native.Schedule(native.Children.Single(node => node.Id == child), tag,
                variables.ToDictionary(pair => pair.Key, pair => JsonNode.Parse(pair.Value.GetRawText()), StringComparer.Ordinal), retryable: false);
        }

        public override string ActivityId => context.ActivityId;
        public override string ActivationId => context.ActivationId;
        public override IReadOnlyList<ChildActivation> Running => context.Running;
        public override string? StartAt => context.StartAt;
        public override IReadOnlyList<string> Children(string slot) => context.Children(slot);
        public override T? Structure<T>() where T : default => context.Structure<T>();
        public override JsonElement? Input(string key) => context.Input(key);
        public override T? GetState<T>() where T : default => context.GetState<T>();
        public override void SetState<T>(T state) => context.SetState(state);
        public override void Cancel(string activation) => context.Cancel(activation);
        public override void Complete(string outcome = "Done", JsonElement? result = null) => context.Complete(outcome, result);
        public override void CompleteWithOutcomes(IReadOnlyList<string> outcomes, JsonElement? result = null) => context.CompleteWithOutcomes(outcomes, result);
        public override bool CompleteIfDescendantFaulted() => context.CompleteIfDescendantFaulted();
        public override void Fault(Elsa.Activities.ActivityFault fault) => context.Fault(fault);
        public override void PropagateChildFault(Elsa.Activities.ChildFaulted child) => context.PropagateChildFault(child);
        public override void Record(JsonElement entry) => context.Record(entry);
    }
}

/// <summary>Reads the graph of a Flowchart node, and what the shipped Flowchart keeps of it in its frame.</summary>
public static class FlowchartReader
{
    private static readonly ConditionalWeakTable<Node, Material> Graphs = new();

    public static bool IsFlowchart(this Node node) => node.Hosted?.Activity == Compiled.Types.Flowchart;

    public static FlowchartGraph GraphOf(Node flowchart) => Read(flowchart).Graph;

    public static FlowchartStructure StructureOf(Node flowchart) => Read(flowchart).Structure;

    public static FlowchartExecutionState? EngineState(JsonNode? frame) =>
        frame?["state"] is not { } state ? null : (state["engine"] ?? state).Deserialize<FlowchartExecutionState>(JsonBaseline.Options);

    /// <summary>The path a child of a Flowchart runs on, from the tag it was scheduled with.</summary>
    public static string? PathOf(string? tag) => tag?.Split('|')[0];

    /// <summary>An installed container's own journal entry, which the engine writes behind the frame and the node that recorded it.</summary>
    public static string OwnEntry(string entry) => entry.StartsWith("activity:", StringComparison.Ordinal) ? entry.Split(':', 4)[3] : entry;

    private static Material Read(Node flowchart) => Graphs.GetValue(flowchart, static node =>
    {
        var prepared = node.PreparedStructure!;
        var structure = prepared["structure"].Deserialize<FlowchartStructure>(JsonBaseline.Options)!;
        return new(FlowchartGraph.From(prepared["children"].Deserialize<FlowchartNode[]>(JsonBaseline.Options)!, structure), structure);
    });

    private sealed record Material(FlowchartGraph Graph, FlowchartStructure Structure);
}
