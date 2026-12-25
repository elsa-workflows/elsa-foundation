using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kernel.Native;

internal enum StructuredMigrationFinding
{
    UnsupportedCheckpoint,
    VariableDeclarations,
    ValuePolicy,
    LiveNode,
    LiveParent,
    AuthoredNode,
    SequencePrefix,
    ChildLayout,
}

/// <summary>Checks the structured Native subset against a committed checkpoint without making a turn.</summary>
internal static class StructuredMigration
{
    // The caller verifies that the actor is running or suspended, its bound definition is source,
    // and the checkpoint is at a readable model and activity version.
    internal static StructuredMigrationFinding? Validate(Workflow source, Workflow target, NativeState state) =>
        Validate(source, target, state, null, out _);

    internal static StructuredMigrationFinding? Validate(Workflow source, Workflow target, NativeState state,
        INativeHostedComposites? hostedComposites, out Dictionary<string, JsonNode?> migratedStates)
    {
        migratedStates = new(StringComparer.Ordinal);
        if (!state.Started || state.Mode is not (Modes.Balanced or Modes.Durable) ||
            (state.Frames.Count == 0 && state.Agenda.Count == 0) ||
            state.Waits.Values.Any(wait => wait.Kind is "job" || !state.Frames.ContainsKey(wait.Frame)) ||
            state.InterventionEnabled || state.CheckpointControl || state.Inboxes is { Count: > 0 })
            return StructuredMigrationFinding.UnsupportedCheckpoint;

        // This slice compares the declaration set. Adding defaults to an existing scope belongs to the apply step.
        // A value is where the source put it, so the target has to look for it there.
        if (!SameEntries(source.Variables, target.Variables, SameJson) ||
            !SameEntries(source.VariableStorage, target.VariableStorage, (before, after) => before == after) ||
            !SameEntries(source.OutputStorage, target.OutputStorage, (before, after) => before == after) ||
            !SameEntries(source.StoredInputs, target.StoredInputs, (before, after) => before.Storage == after.Storage && SameJson(before.Default, after.Default)))
            return StructuredMigrationFinding.VariableDeclarations;

        // A live node keeps its bindings, and the policy would change what its unchanged JavaScript bindings and programs
        // yield, a live loop's condition included. The check does not look for JavaScript on the live nodes, so it also
        // refuses a workflow that has none.
        if (source.UndefinedAsNull != target.UndefinedAsNull || source.DefaultOnNull != target.DefaultOnNull || source.IncidentStrategy != target.IncidentStrategy)
            return StructuredMigrationFinding.ValuePolicy;

        var live = new HashSet<string>(state.Results.Keys, StringComparer.Ordinal);
        if (state.TriggerNode is { } trigger) live.Add(trigger);
        foreach (var frame in state.Frames.Values)
        {
            live.Add(frame.Node);
            if (frame.Results is { } pass) live.UnionWith(pass.Keys);
        }
        foreach (var work in state.Agenda)
            if (work.Node is { } node) live.Add(node);

        foreach (var node in live.ToArray())
            for (var parent = source.Parents.GetValueOrDefault(node); parent is not null; parent = source.Parents.GetValueOrDefault(parent.Id))
                live.Add(parent.Id);

        var comparisons = new List<(Node Before, Node After)>(live.Count);
        foreach (var id in live.Order(StringComparer.Ordinal))
        {
            if (!source.Nodes.TryGetValue(id, out var before) || !target.Nodes.TryGetValue(id, out var after) ||
                before.Type != after.Type || !SameJson(Values.From(before.Hosted), Values.From(after.Hosted)))
                return StructuredMigrationFinding.LiveNode;
            if (source.Parents.GetValueOrDefault(id)?.Id != target.Parents.GetValueOrDefault(id)?.Id)
                return StructuredMigrationFinding.LiveParent;
            if (!SameAuthoredNode(before, after))
                return StructuredMigrationFinding.AuthoredNode;
            comparisons.Add((before, after));
        }

        var framesByNode = state.Frames.Values.ToLookup(frame => frame.Node, StringComparer.Ordinal);
        var starts = state.Agenda.Where(work => !work.Resume && !work.Gone && work.Node is not null)
            .Select(work => work.Node!).ToHashSet(StringComparer.Ordinal);
        var children = state.Frames.Values.Select(frame => (frame.Parent, Node: (string?)frame.Node))
            .Concat(state.Agenda.Where(work => work.Node is not null).Select(work => (work.Parent, work.Node)))
            .ToLookup(child => child.Parent, child => child.Node!, StringComparer.Ordinal);
        foreach (var (before, after) in comparisons)
        {
            if (!typeof(CompositeActivity).IsAssignableFrom(before.Type)) continue;
            if (before.Type == typeof(HostedComposite))
            {
                // A scheduled start has no composite state to transform; the target gets its own fresh callback.
                foreach (var frame in framesByNode[before.Id])
                {
                    if (hostedComposites is null || after.Hosted is not { } registration)
                        return StructuredMigrationFinding.UnsupportedCheckpoint;
                    var composite = new NativeHostedComposite(registration.Activity, registration.PinnedVersion, registration.Outcomes);
                    if (!hostedComposites.TryMigrateStructure(composite, before.Structure, after.Structure, frame.State, out var prepared))
                        return StructuredMigrationFinding.UnsupportedCheckpoint;
                    if (!JsonNode.DeepEquals(frame.State, prepared)) migratedStates.Add(frame.Id, prepared);
                }
                continue;
            }

            // The standalone Native simulator has its own authored nodes. Each opt-in supplies its own rule.
            if (!typeof(IPrototypeStructureMigration).IsAssignableFrom(before.Type))
                return StructuredMigrationFinding.UnsupportedCheckpoint;
            var prototype = (IPrototypeStructureMigration)Activator.CreateInstance(before.Type)!;
            var selections = framesByNode[before.Id].Select(frame => children[frame.Id].ToArray()).ToArray();
            var scheduledOnly = !framesByNode.Contains(before.Id) && starts.Contains(before.Id);
            if (prototype.ValidateStructure(before, after, selections, scheduledOnly) is { } refusal) return refusal;
        }

        return null;
    }

    private static bool SameAuthoredNode(Node before, Node after) =>
        before.Slot == after.Slot && before.JobTimeout == after.JobTimeout &&
        before.OutputAssignment == after.OutputAssignment &&
        SameCompositeVariables(before.CompositeVariables, after.CompositeVariables) &&
        (before.Script is null ? after.Script is null : before.Script.SameAs(after.Script)) &&
        SameEntries(before.Inputs, after.Inputs, SameBinding) &&
        SameEntries(before.Captures, after.Captures, StringComparer.Ordinal.Equals) &&
        SameEntries(before.CaptureConversions, after.CaptureConversions, (left, right) => left == right) &&
        SameEntries(before.ResultStorage, after.ResultStorage, (left, right) => left == right) &&
        before.Connections.SequenceEqual(after.Connections) &&
        SameEntries(before.Gateways, after.Gateways, (left, right) => left == right) &&
        JsonNode.DeepEquals(NativeRecoveryMaterial.DescribeCases(before), NativeRecoveryMaterial.DescribeCases(after)) &&
        JsonNode.DeepEquals(NativeRecoveryMaterial.DescribeGraph(before), NativeRecoveryMaterial.DescribeGraph(after));

    private static bool SameCompositeVariables(IReadOnlyDictionary<string, NativeCompositeVariable>? before,
        IReadOnlyDictionary<string, NativeCompositeVariable>? after) => before is null || after is null
        ? before is null && after is null
        : SameEntries(before, after, (left, right) => JsonNode.DeepEquals(left.Declaration, right.Declaration));

    private static bool SameBinding(Binding before, Binding after) =>
        (before, after) switch
        {
            (LiteralBinding left, LiteralBinding right) => SameJson(left.Value, right.Value),
            (VariableBinding left, VariableBinding right) => left == right,
            (ResultBinding left, ResultBinding right) => left == right,
            (SegmentedResultBinding left, SegmentedResultBinding right) => left.Node == right.Node &&
                left.Segments.SequenceEqual(right.Segments, StringComparer.Ordinal),
            (ExpressionBinding left, ExpressionBinding right) => left == right,
            (InstanceBinding left, InstanceBinding right) => left == right,
            (HostExpressionBinding left, HostExpressionBinding right) => JsonNode.DeepEquals(
                NativeRecoveryMaterial.DescribeBinding(left), NativeRecoveryMaterial.DescribeBinding(right)),
            (ConvertedBinding left, ConvertedBinding right) => left.Conversion == right.Conversion && left.Part == right.Part && SameBinding(left.Source, right.Source),
            _ => false,
        };

    // Native copies each root literal before hydration. An activity can inspect the options and typed
    // values of that copy, including options inherited by children and raw tokens in parsed JSON.
    private static bool SameJson(JsonNode? before, JsonNode? after) =>
        SameClonedNode(before?.DeepClone(), after?.DeepClone());

    private static bool SameClonedNode(JsonNode? before, JsonNode? after)
    {
        if (before?.Options?.PropertyNameCaseInsensitive != after?.Options?.PropertyNameCaseInsensitive)
            return false;
        return (before, after) switch
        {
            (null, null) => true,
            (JsonObject left, JsonObject right) =>
                left.Count == right.Count && left.Zip(right).All(pair =>
                    pair.First.Key == pair.Second.Key && SameClonedNode(pair.First.Value, pair.Second.Value)),
            (JsonArray left, JsonArray right) =>
                left.Count == right.Count && left.Zip(right).All(pair => SameClonedNode(pair.First, pair.Second)),
            (JsonValue left, JsonValue right) => SameScalar(left, right),
            _ => false,
        };
    }

    private static bool SameScalar(JsonValue before, JsonValue after)
    {
        if (before.GetType() != after.GetType() || before.ToJsonString() != after.ToJsonString()) return false;
        var left = before.GetValue<object>();
        var right = after.GetValue<object>();
        if (left is JsonElement element)
            return right is JsonElement other && element.GetRawText() == other.GetRawText();
        return left.GetType() == right.GetType() && left.Equals(right);
    }

    private static bool SameEntries<T>(IReadOnlyDictionary<string, T> before, IReadOnlyDictionary<string, T> after, Func<T, T, bool> equals)
    {
        if (before.Count != after.Count) return false;
        var left = before.OrderBy(entry => entry.Key, StringComparer.Ordinal);
        var right = after.OrderBy(entry => entry.Key, StringComparer.Ordinal);
        return left.Zip(right).All(pair => pair.First.Key == pair.Second.Key && equals(pair.First.Value, pair.Second.Value));
    }
}
