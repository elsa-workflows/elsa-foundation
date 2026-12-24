using System.Globalization;
using System.Text.Json;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.ActivityMap.Rewrites;
using Elsa3.Mapping.Resolution;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// Converts one Elsa 3 flowchart's connections into the Elsa 4 Flowchart's <c>connections</c> and <c>startNodeId</c>
/// (spec 239, research R-4 to R-8). Runs after every node is normalized, so each child's Elsa 4 outcomes are known.
/// FlowFork, FlowJoin and Start leave no node (G-2): a fork becomes fan-out connections, a join the implicit join of
/// what follows it, Start the start node. The exception is a join that goes on with the first of several waiting
/// branches: it becomes a Parallel that holds them (<see cref="Elsa3FirstBranchWins"/>). A shape Elsa 4 cannot express exactly is reported with a stable code (G-1);
/// a connection Elsa 3 never follows is removed with a warning (G-7). Nothing throws for input.
/// </summary>
internal static class Elsa3FlowchartGraphBuilder
{
    public const string FlowchartActivityTypeKey = "Elsa.Flowchart";
    public const string ActivitiesSlot = "Flowchart.Activities";
    private const string ConnectionsField = "connections";
    private const string StartNodeIdField = "startNodeId";
    private const string Done = Elsa3ActivityOutcomes.Done;
    private const string Break = "Break";
    private const string BulkCompleted = "Completed";
    private const string BulkCanceled = "Canceled";
    private const string SwitchCaseSlot = "Switch.Case";
    private const string MatchPlaceholder = "{match}";
    // Same spelling as Elsa3BuiltInActivityMap.ValueOutcomesPlaceholder: every outcome a node derives from its value input.
    private const string ValueOutcomesPlaceholder = "{valueOutcomes}";
    private const string FlowSwitchType = "Elsa.FlowSwitch";
    private static readonly HashSet<string> TerminalTypes = new(StringComparer.Ordinal) { "Elsa.Complete", "Elsa.End", "Elsa.Break" };

    /// <summary>Whether <paramref name="node"/> converts to the Elsa 4 Flowchart.</summary>
    public static bool IsFlowchart(Elsa3NodePlan? node) =>
        StringComparer.Ordinal.Equals(node?.Resolved?.ActivityTypeKey, FlowchartActivityTypeKey);

    /// <summary>Builds the graph of <paramref name="flowchart"/>; on any error nothing is written and the errors are reported.</summary>
    public static ValueTask BuildAsync(Elsa3ConversionPlan plan, Elsa3NodePlan flowchart, Elsa3ActivityResolver resolver, CancellationToken cancellationToken) =>
        new Graph(plan, flowchart).BuildAsync(resolver, cancellationToken);

    private sealed record Edge(int Index, Elsa3Activity Source, string Port, Elsa3Activity Target)
    {
        /// <summary>The Elsa 4 ports this connection becomes; constructs keep <c>Done</c> until they are collapsed.</summary>
        public IReadOnlyList<string> Elsa4Ports { get; set; } = [];
    }

    private enum JoinMode { WaitAll, WaitAllActive, WaitAny }

    private sealed class Graph(Elsa3ConversionPlan plan, Elsa3NodePlan flowchart)
    {
        private readonly List<Elsa3Activity> _children = flowchart.Slots
            .Where(slot => StringComparer.Ordinal.Equals(slot.SlotName, ActivitiesSlot) && slot.Child is not null)
            .Select(slot => slot.Child!)
            .ToList();
        private bool _failed;

        public async ValueTask BuildAsync(Elsa3ActivityResolver resolver, CancellationToken cancellationToken)
        {
            var edges = CollectEdges();
            ChainFollowers(edges);
            // Elsa 3 picks the start among children no connection leads into, dead connections included (#6307).
            var inbound = new HashSet<Elsa3Activity>(edges.Select(edge => edge.Target), ReferenceEqualityComparer.Instance);
            edges = DropDeadEdges(edges);
            MapPorts(edges);
            if (_failed)
                return;

            var start = StartCandidate(inbound);
            var forward = RemoveLoops(edges, start);
            var races = CheckJoins(edges, forward);
            if (_failed)
                return;

            foreach (var (join, branches) in races)
                await ReplaceJoinAsync(join, branches, edges, resolver, cancellationToken);
            if (_failed)
                return;

            var collapsed = Collapse(edges, ref start);
            CheckStartTriggers(collapsed, start);
            if (_failed)
                return;

            Write(collapsed, start);
        }

        // ── Stage 1: connections → edges ──────────────────────────────────────────────────────────────────────────

        private List<Edge> CollectEdges()
        {
            var edges = new List<Edge>();
            var connections = flowchart.Node.Connections ?? [];
            var byId = new Dictionary<string, Elsa3Activity>(StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            var duplicates = new HashSet<Elsa3Activity>(ReferenceEqualityComparer.Instance);
            foreach (var child in _children)
            {
                if (!string.IsNullOrWhiteSpace(child.Id))
                    Register(child.Id, child);
                Register(Elsa3ConversionDiagnostics.NodeId(child), child);
            }

            for (var index = 0; index < connections.Count; index++)
            {
                var connection = connections[index];
                var sourceId = connection?.Source?.Activity;
                var targetId = connection?.Target?.Activity;
                // A shared id is already refused where the second child registered it; never guess which child it means.
                if (new[] { sourceId, targetId }.Any(id => id is not null && ambiguous.Contains(id)))
                    continue;

                var source = sourceId is null ? null : byId.GetValueOrDefault(sourceId);
                var target = targetId is null ? null : byId.GetValueOrDefault(targetId);
                var port = string.IsNullOrWhiteSpace(connection?.Source?.Port) ? Done : connection!.Source.Port;
                if (source is null || target is null)
                {
                    var missing = source is null ? $"source '{sourceId}'" : $"target '{targetId}'";
                    Report(Elsa3MigrationDiagnosticSeverity.Error, GraphConnectionInvalid, ConnectionPath(index), source ?? flowchart.Node,
                        $"Connection {index} of flowchart '{NodeId(flowchart.Node)}' names {missing}, which is not an activity of this flowchart.",
                        "Remove the connection, or connect it to an activity of the same flowchart, before converting.",
                        ConnectionMetadata(target is null ? targetId : NodeId(target), port));
                    continue;
                }

                edges.Add(new Edge(index, source, port, target));
            }

            return edges;

            void Register(string id, Elsa3Activity child)
            {
                if (byId.TryAdd(id, child) || ReferenceEquals(byId[id], child))
                    return;

                ambiguous.Add(id);
                // Reported once per child, even when both its Id and its NodeId collide.
                if (!duplicates.Add(child))
                    return;
                Error(GraphDuplicateNodeId, plan.Find(child)!.JsonPath, child,
                    $"'{NodeId(child)}' ({child.Type}) uses id '{id}', which activity '{NodeId(byId[id])}' of flowchart '{NodeId(flowchart.Node)}' already uses. Connections and Elsa 4 node ids need one activity per id.",
                    "Give every activity of the flowchart a unique id before converting.");
            }
        }

        /// <summary>
        /// A node followed by synthesized nodes (HttpEndpoint projections, plan D-12) hands its outbound connections to the
        /// last of them, and the chain is joined on <c>Done</c>.
        /// </summary>
        private void ChainFollowers(List<Edge> edges)
        {
            foreach (var child in _children.ToArray())
            {
                if (plan.Find(child) is not { FollowedBy.Count: > 0 } childPlan)
                    continue;

                var chain = new[] { child }.Concat(childPlan.FollowedBy).ToArray();
                for (var index = 0; index < edges.Count; index++)
                {
                    if (ReferenceEquals(edges[index].Source, child))
                        edges[index] = edges[index] with { Source = chain[^1] };
                }

                for (var link = 0; link < chain.Length - 1; link++)
                    edges.Add(new Edge(-1, chain[link], Done, chain[link + 1]));
            }
        }

        // ── Stage 2: connections Elsa 3 never follows, and construct ports ───────────────────────────────────────

        private List<Edge> DropDeadEdges(List<Edge> edges)
        {
            var kept = new List<Edge>();
            var branchesByFork = new Dictionary<Elsa3Activity, IReadOnlyList<string>?>(ReferenceEqualityComparer.Instance);
            foreach (var edge in edges)
            {
                if (TerminalTypes.Contains(edge.Source.Type ?? string.Empty))
                {
                    EdgeWarning(DeadConnectionRemoved, edge,
                        $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' ({edge.Source.Type}), which ends its flowchart or workflow, so Elsa 3 never follows it; it is removed.",
                        "Remove the connection from the Elsa 3 workflow.");
                    continue;
                }

                if (IsBulkDispatchRoute(edge))
                {
                    DropBulkDispatchRoute(edge, edges);
                    continue;
                }

                switch (Construct(edge.Source))
                {
                    case Elsa3GraphConstructKind.Fork:
                        if (!branchesByFork.TryGetValue(edge.Source, out var branches))
                            branchesByFork[edge.Source] = branches = ForkBranches(edge.Source);
                        if (branches is null)
                            continue; // reported once per fork
                        if (!(branches.Count == 0 ? StringComparer.Ordinal.Equals(edge.Port, Done) : branches.Contains(edge.Port, StringComparer.Ordinal)))
                        {
                            EdgeWarning(DeadConnectionRemoved, edge,
                                $"Connection {edge.Index} leaves fork '{NodeId(edge.Source)}' on '{edge.Port}', which is not one of its branches, so Elsa 3 never follows it; it is removed.",
                                "Remove the connection, or add the branch to the fork, in the Elsa 3 workflow.");
                            continue;
                        }

                        edge.Elsa4Ports = [Done];
                        break;
                    case Elsa3GraphConstructKind.Join:
                    case Elsa3GraphConstructKind.Start:
                        if (!StringComparer.Ordinal.Equals(edge.Port, Done))
                        {
                            EdgeError(GraphOutcomeUnmapped, edge,
                                $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' ({edge.Source.Type}) on '{edge.Port}'; it only completes with 'Done'.",
                                "Connect from 'Done' before converting.");
                            continue;
                        }

                        edge.Elsa4Ports = [Done];
                        break;
                }

                kept.Add(edge);
            }

            return kept;
        }

        private bool IsBulkDispatchRoute(Edge edge) =>
            StringComparer.Ordinal.Equals(plan.Find(edge.Source)?.Resolved?.ActivityTypeKey, Elsa3BuiltInActivityMap.BulkDispatchWorkflows) &&
            edge.Port is BulkCompleted or BulkCanceled;

        /// <summary>
        /// Spec 1242 FR-017. Elsa 4 BulkDispatchWorkflows completes with <c>Done</c> only. Elsa 3 emitted <c>Completed</c>
        /// together with <c>Done</c> when it waited and had items, and declared <c>Canceled</c> but never emitted it. A
        /// <c>Completed</c> connection is dropped silently where <c>Done</c> already reaches its target; with a literal-false
        /// wait, Elsa 3 never followed it. A connection Elsa 3 never followed is dropped with a warning, unless it leads to a
        /// WaitAll join, which would then run where Elsa 3 never ran it. Anything else has no faithful meaning and is refused.
        /// </summary>
        private void DropBulkDispatchRoute(Edge edge, List<Edge> edges)
        {
            var waitAll = Construct(edge.Target) == Elsa3GraphConstructKind.Join &&
                          ReadJoinMode(plan.Find(edge.Target)!) is JoinMode.WaitAll or null;
            var neverWaits = plan.BulkDispatches.TryGetValue(edge.Source, out var bulk) && bulk.NeverWaits;
            var neverEmitted = edge.Port == BulkCanceled || neverWaits;
            if (neverEmitted && !waitAll)
            {
                EdgeWarning(DeadConnectionRemoved, edge,
                    edge.Port == BulkCanceled
                        ? $"Connection {edge.Index} leaves bulk dispatch '{NodeId(edge.Source)}' on 'Canceled', which Elsa 3 declares but never emits, so Elsa 3 never follows it; it is removed."
                        : $"Connection {edge.Index} leaves bulk dispatch '{NodeId(edge.Source)}' on 'Completed', which Elsa 3 emits only when it waits for its children, and this one never waits; it is removed.",
                    "Remove the connection from the Elsa 3 workflow.");
                return;
            }

            if (!neverEmitted && !waitAll && edges.Any(other =>
                    ReferenceEquals(other.Source, edge.Source) && ReferenceEquals(other.Target, edge.Target) &&
                    StringComparer.Ordinal.Equals(other.Port, Done)))
                return; // Done already reaches the target, as Completed did.

            EdgeError(BulkDispatchOutcomeRoute, edge,
                waitAll
                    ? $"Connection {edge.Index} leaves bulk dispatch '{NodeId(edge.Source)}' on '{edge.Port}' into WaitAll join '{NodeId(edge.Target)}'. The Elsa 4 activity completes with 'Done' only, and dropping the connection would let the join run where Elsa 3 never ran it."
                    : $"Connection {edge.Index} leaves bulk dispatch '{NodeId(edge.Source)}' on '{edge.Port}'. The Elsa 4 activity completes with 'Done' only, after every child has ended when its children are awaited.",
                "Connect the follow-up to 'Done' before converting.");
        }

        /// <summary>A fork's literal branches; null (reported) when Elsa 3 computes them at run time.</summary>
        private IReadOnlyList<string>? ForkBranches(Elsa3Activity fork)
        {
            var forkPlan = plan.Find(fork)!;
            if (forkPlan.GraphConstructSetting is not { } setting || !Elsa3TypedValues.IsBound(setting))
                return [];
            if (Elsa3TerminalPlacementRewrite.TryReadNameList(setting, out var text, out var names) && names is not null)
                return names;

            Error(UnsupportedMode, $"{forkPlan.JsonPath}.branches", fork,
                names is null && text.Length > 0
                    ? $"Fork '{NodeId(fork)}' has branches that cannot be read as a list of names."
                    : $"Fork '{NodeId(fork)}' gets its branches from an expression. The conversion needs the branches as a fixed list, because each branch becomes connections of the Elsa 4 flowchart.",
                "In Elsa 3, write the fork's branches as a fixed list of names, such as [\"Approve\", \"Reject\"], and run the migration again.");
            return null;
        }

        // ── Stage 3: Elsa 3 ports → Elsa 4 ports ─────────────────────────────────────────────────────────────────

        private void MapPorts(List<Edge> edges)
        {
            foreach (var edge in edges.ToArray())
            {
                if (Construct(edge.Source) is not null)
                    continue;

                var sourcePlan = plan.Find(edge.Source);
                if (sourcePlan?.Resolved is not { } resolved)
                {
                    // The node itself is unconvertible and already reported; its connections cannot be routed.
                    _failed = true;
                    continue;
                }

                var rule = resolved.Entry?.Outcomes.FirstOrDefault(candidate => StringComparer.Ordinal.Equals(candidate.Elsa3Outcome, edge.Port));
                if (rule is not null)
                {
                    if (rule.Elsa4Outcomes.Count == 0)
                    {
                        EdgeError(NoCounterpart, edge,
                            $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' on '{edge.Port}', which has no Elsa 4 counterpart: {rule.UnsupportedReason}",
                            "In Elsa 3, remove this connection, or reach the activities behind it from an outcome that does convert, and run the migration again.");
                        continue;
                    }

                    if (rule.Elsa4Outcomes.Contains(ValueOutcomesPlaceholder, StringComparer.Ordinal) && ValueOutcomes(sourcePlan) is null)
                    {
                        EdgeError(GraphOutcomeUnmapped, edge,
                            $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' on '{edge.Port}'. Elsa 3 followed it for every outcome that the activity's input names, and an expression gives that input, so the conversion cannot tell which outcomes there are.",
                            "In Elsa 3, write the input's values as a fixed list (status codes [200, 404], for example), and run the migration again. The connection then converts to a connection from each of those outcomes.");
                        continue;
                    }

                    edge.Elsa4Ports = rule.Elsa4Outcomes
                        .SelectMany(outcome => StringComparer.Ordinal.Equals(outcome, MatchPlaceholder)
                            ? SwitchMatches(sourcePlan)
                            : StringComparer.Ordinal.Equals(outcome, ValueOutcomesPlaceholder) ? ValueOutcomes(sourcePlan)! : [outcome])
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    continue;
                }

                if (Emits(sourcePlan, edge.Port))
                {
                    edge.Elsa4Ports = [edge.Port];
                    continue;
                }

                if (CaseVariantOutcome(resolved, sourcePlan, edge.Port) is { } outcome)
                {
                    DropCaseVariant(edge, outcome, edges);
                    continue;
                }

                if (resolved.Entry is not null && resolved.Outcomes.Dynamic is { UnmatchedOutcome: not null } valueOutcomes &&
                    DynamicItems(sourcePlan, valueOutcomes.SourceInputKey) is { } items)
                {
                    // #6306: a built-in map entry (FlowSendHttpRequest, whose Elsa 3 and Elsa 4 inputs agree) whose activity has a catch-all (SendHttpRequest's "Unmatched status code") completes only with the
                    // input's items or the catch-all, so with the items known the port is one Elsa 3 never fired either, or
                    // the input was refused and its own diagnostic says why; "list them literally" would not help. Without
                    // a catch-all (RunJavaScript's possible outcomes) the run time may complete with any name, so the
                    // generic refusal below stays.
                    EdgeError(GraphOutcomeUnmapped, edge,
                        $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' on '{edge.Port}', which its Elsa 4 activity does not emit (it emits {Describe(EmittedOutcomes(sourcePlan))}). " +
                        (items.Count == 0
                            ? $"Its outcomes come from input '{valueOutcomes.SourceInputKey}', which names none after conversion (when it was refused, its own diagnostic says why)."
                            : $"Its outcomes come from input '{valueOutcomes.SourceInputKey}', which does not name '{edge.Port}', so Elsa 3 never fired this connection either."),
                        items.Count == 0
                            ? $"Name '{edge.Port}' in '{valueOutcomes.SourceInputKey}' (or resolve that input's diagnostic), or remove the connection, before converting."
                            : int.TryParse(edge.Port, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)
                                ? $"Add '{edge.Port}' to '{valueOutcomes.SourceInputKey}' so the activity can complete with it, or remove the connection, before converting."
                                : "Remove the connection, or reconnect it from an outcome the activity has, before converting.");
                    continue;
                }

                EdgeError(GraphOutcomeUnmapped, edge,
                    $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' on '{edge.Port}', which its Elsa 4 activity does not emit (it emits {Describe(EmittedOutcomes(sourcePlan))}).",
                    "In Elsa 3, connect from an outcome the activity has, and run the migration again. When its outcomes come from an input (status codes, possible outcomes), write them there as a fixed list first.");
            }
        }

        /// <summary>
        /// The outcome <paramref name="port"/> differs from only in case (a <c>default</c> connection on a Switch that
        /// completes with <c>Default</c>), or null. Elsa 3's Flowchart follows a connection only when its port equals an
        /// outcome ordinally, in both its counter- and token-based modes, and reads ports unchanged (elsa-core 3.6.3), so
        /// such a connection never ran (#6307).
        /// </summary>
        /// <remarks>
        /// Only for a built-in map entry, whose Elsa 3 outcomes are known: a replacement's or alias's outcomes are Elsa 4
        /// names, as is an outcome only the Elsa 4 activity has. And only when the outcomes are all known: an activity whose input names outcomes without a catch-all
        /// (RunJavaScript's possible outcomes) may complete with any name at run time, so the port may have fired.
        /// </remarks>
        private static string? CaseVariantOutcome(Elsa3ResolvedActivity resolved, Elsa3NodePlan node, string port)
        {
            if (resolved.Entry is not { } entry || resolved.Outcomes.Dynamic is { UnmatchedOutcome: null } || EmittedOutcomes(node) is null)
                return null;

            // Only names Elsa 3 completed with are candidates, so the warning never points at an Elsa 4 port (If's True,
            // Switch's Break): the map entry's Elsa 3 outcomes, and a FlowSwitch's case labels (3.6.3 FlowSwitch completes
            // with the matching labels, else Default). A structural Switch completed with Done, whatever its cases.
            var labels = StringComparer.Ordinal.Equals(entry.Elsa3TypeName, FlowSwitchType) ? SwitchMatches(node) : [];
            return entry.Elsa3Outcomes.Concat(labels)
                .FirstOrDefault(outcome => StringComparer.OrdinalIgnoreCase.Equals(outcome, port));
        }

        /// <summary>
        /// Removes a connection Elsa 3 never followed because its port differs from an outcome only in case, with a
        /// warning. Into a WaitAll join, or one whose mode an expression decides, it is refused instead: dropping it would let the join run where Elsa 3 kept it
        /// waiting on that connection, as for a bulk dispatch's never-emitted route.
        /// </summary>
        private void DropCaseVariant(Edge edge, string outcome, List<Edge> edges)
        {
            if (Construct(edge.Target) == Elsa3GraphConstructKind.Join && ReadJoinMode(plan.Find(edge.Target)!) is JoinMode.WaitAll or null)
            {
                EdgeError(GraphOutcomeUnmapped, edge,
                    $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' on '{edge.Port}', which Elsa 3 never followed (the activity completes with '{outcome}', and Elsa 3 matches outcome names case-sensitively), into join '{NodeId(edge.Target)}', which waits for all its connections (WaitAll, or a mode an expression decides); dropping it would let the join run where Elsa 3 never ran it.",
                    $"Connect it from '{outcome}' if it should run, or remove it, before converting.");
                return;
            }

            EdgeWarning(DeadConnectionRemoved, edge,
                $"Connection {edge.Index} leaves '{NodeId(edge.Source)}' on '{edge.Port}', but the activity completes with '{outcome}' and Elsa 3 matches outcome names case-sensitively, so Elsa 3 never follows it; it is removed.",
                $"Remove the connection from the Elsa 3 workflow, or connect it from '{outcome}' if it should run.");
            edges.Remove(edge);
        }

        private static bool Emits(Elsa3NodePlan node, string port) =>
            EmittedOutcomes(node) is { } emitted && emitted.Contains(port, StringComparer.Ordinal);

        /// <summary>
        /// Every outcome the node can complete with, or null when an input bound by expression decides them. Mirrors the
        /// publish compiler: with configured items, an activity that selects on every completion has no <c>Done</c> and
        /// one that may choose no branch keeps it; an activity with no outcome at all completes with <c>Done</c> (spec 1208).
        /// </summary>
        private static IReadOnlyList<string>? EmittedOutcomes(Elsa3NodePlan node)
        {
            var outcomes = node.Resolved!.Outcomes;
            var emitted = outcomes.Ports.Concat(SwitchMatches(node)).ToList();
            if (outcomes.Dynamic is { } dynamic)
            {
                if (DynamicItems(node, dynamic.SourceInputKey) is not { } items)
                    return null;
                if (items.Count > 0)
                {
                    emitted.AddRange(items);
                    if (dynamic.UnmatchedOutcome is { } unmatched)
                        emitted.Add(unmatched);
                    if (dynamic.SelectsOnEveryCompletion)
                        emitted.RemoveAll(outcome => StringComparer.Ordinal.Equals(outcome, Done));
                    else
                        emitted.Add(Done);
                }
            }

            if (emitted.Count == 0)
                emitted.Add(Done);
            return emitted.Distinct(StringComparer.Ordinal).ToArray();
        }

        /// <summary>The outcomes a node derives from its value input (items and catch-all), <c>[Done]</c> without items, or null for an expression.</summary>
        private static IReadOnlyList<string>? ValueOutcomes(Elsa3NodePlan node)
        {
            if (node.Resolved!.Outcomes.Dynamic is not { } dynamic)
                return [Done];
            if (DynamicItems(node, dynamic.SourceInputKey) is not { } items)
                return null;
            if (items.Count == 0)
                return [Done];
            return dynamic.UnmatchedOutcome is { } unmatched ? [.. items, unmatched] : items;
        }

        private static IEnumerable<string> SwitchMatches(Elsa3NodePlan node) =>
            node.Slots.Where(slot => StringComparer.Ordinal.Equals(slot.SlotName, SwitchCaseSlot) && slot.Label is not null).Select(slot => slot.Label!);

        /// <summary>The literal items of the input that names a node's dynamic outcomes; empty when unset, null when an expression decides them.</summary>
        private static IReadOnlyList<string>? DynamicItems(Elsa3NodePlan node, string inputKey)
        {
            var value = node.Node.AdditionalProperties.FirstOrDefault(item => StringComparer.OrdinalIgnoreCase.Equals(item.Key, inputKey)).Value;
            if (value.ValueKind == JsonValueKind.Undefined || !Elsa3TypedValues.IsBound(value))
                return [];

            string? text = null;
            if (Elsa3TypedValues.TryGetLiteral(value, out var literal))
                text = literal;
            else if (Elsa3TypedValues.TryGetExpression(value, out var type, out var expression) &&
                     string.Equals(type, "Object", StringComparison.OrdinalIgnoreCase))
                text = expression.ValueKind == JsonValueKind.String ? expression.GetString() : expression.GetRawText();
            if (text is null)
                return null;

            try
            {
                using var document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind != JsonValueKind.Array)
                    return null;
                return document.RootElement.EnumerateArray()
                    .Select(item => item.ValueKind switch
                    {
                        JsonValueKind.String => item.GetString(),
                        JsonValueKind.Number => item.GetRawText(),
                        _ => null
                    })
                    .OfType<string>()
                    .ToArray();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // ── Stage 4: start node and loops ────────────────────────────────────────────────────────────────────────

        /// <summary>Elsa 3's start order without the run-time trigger: Start, first start-capable child, first child with no inbound connection, first child.</summary>
        /// <param name="targets">Every child a connection leads into, before connections Elsa 3 never follows are dropped.</param>
        private Elsa3Activity? StartCandidate(HashSet<Elsa3Activity> targets)
        {
            return _children.FirstOrDefault(child => Construct(child) == Elsa3GraphConstructKind.Start)
                   ?? _children.FirstOrDefault(child => child.CustomProperties?.CanStartWorkflow == true)
                   ?? _children.FirstOrDefault(child => !targets.Contains(child))
                   ?? _children.FirstOrDefault();
        }

        /// <summary>
        /// Classifies back edges by a depth-first walk from the entry points (the start candidate, then every other child
        /// with no inbound connection), and refuses the loops both engines do not run alike. Returns the forward edges.
        /// </summary>
        private List<Edge> RemoveLoops(List<Edge> edges, Elsa3Activity? start)
        {
            if (start is null)
                return edges;

            var targets = edges.Select(edge => edge.Target).ToHashSet(ReferenceEqualityComparer.Instance);
            var entries = new[] { start }.Concat(_children.Where(child => !ReferenceEquals(child, start) && !targets.Contains(child)));
            var state = new Dictionary<Elsa3Activity, int>(ReferenceEqualityComparer.Instance);
            var back = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
            foreach (var entry in entries)
                Walk(entry, edges, state, back);

            var forward = edges.Where(edge => !back.Contains(edge)).ToList();
            foreach (var edge in back)
                CheckLoop(edge, back, forward);
            return forward;
        }

        /// <summary>
        /// A loopback runs its target again at once in both engines, and a join counts only its other connections. Refused:
        /// a loop into a construct that leads to several activities; two loopbacks one completion follows, which Elsa 3 ran
        /// twice; and a join a branch reaches around the loop, whose arrivals no longer match up after the first pass.
        /// </summary>
        private void CheckLoop(Edge loopback, HashSet<Edge> back, List<Edge> forward)
        {
            var head = loopback.Target;
            if (Construct(head) is not null && forward.Count(edge => ReferenceEquals(edge.Source, head)) != 1)
                EdgeError(GraphLoopUnsupported, loopback,
                    $"Connection {loopback.Index} from '{NodeId(loopback.Source)}' loops back to '{NodeId(head)}' ({head.Type}), which does not lead to exactly one activity. Elsa 4 has no activity there to loop back to.",
                    "In Elsa 3, put one activity where the loop starts and connect the loop to it, and run the migration again.");
            else if (back.Any(other => other.Index < loopback.Index && ReferenceEquals(other.Source, loopback.Source) && ReferenceEquals(other.Target, head) && FollowedTogether(other, loopback)))
                EdgeError(GraphLoopUnsupported, loopback,
                    $"Connection {loopback.Index} from '{NodeId(loopback.Source)}' loops back to '{NodeId(head)}', as another connection does that '{NodeId(loopback.Source)}' can follow at the same time. Elsa 3 then ran '{NodeId(head)}' twice; Elsa 4 runs it once.",
                    "In Elsa 3, keep only one of the connections, and run the migration again.");
            else if (JoinReachedAround(head, forward) is { } join)
                EdgeError(GraphLoopUnsupported, loopback,
                    $"Connection {loopback.Index} from '{NodeId(loopback.Source)}' loops back to '{NodeId(head)}', and '{NodeId(join)}' has a connection from that loop and one from a path that does not pass '{NodeId(head)}'. The two no longer match up once the loop repeats: Elsa 3 did not run '{NodeId(join)}' then.",
                    $"In Elsa 3, give the path that does not pass '{NodeId(head)}' its own copy of '{NodeId(join)}' and what follows it, or use a While, For or ForEach activity for the loop. Then run the migration again.");
        }

        /// <summary>Whether one completion can follow both connections: they share an Elsa 4 port, or leave a switch that can match several cases.</summary>
        private static bool FollowedTogether(Edge first, Edge second) =>
            StringComparer.Ordinal.Equals(first.Source.Type, FlowSwitchType) ||
            first.Elsa4Ports.Intersect(second.Elsa4Ports, StringComparer.Ordinal).Any();

        /// <summary>The first join inside or behind the loop at <paramref name="head"/> that a path reaches without passing the head; Elsa 4 refuses such a graph.</summary>
        private Elsa3Activity? JoinReachedAround(Elsa3Activity head, List<Edge> forward)
        {
            if (!forward.Any(edge => ReferenceEquals(edge.Target, head)))
                return null;

            var behind = Reach(head, node => forward.Where(edge => ReferenceEquals(edge.Source, node)).Select(edge => edge.Target));
            return _children.FirstOrDefault(node =>
                !ReferenceEquals(node, head) && behind.Contains(node) &&
                forward.Count(edge => ReferenceEquals(edge.Target, node)) > 1 &&
                Reach(node, current => ReferenceEquals(current, head) ? [] : forward.Where(edge => ReferenceEquals(edge.Target, current)).Select(edge => edge.Source))
                    .Any(ancestor => !ReferenceEquals(ancestor, head) && !forward.Any(edge => ReferenceEquals(edge.Target, ancestor))));
        }

        /// <summary>Every activity <paramref name="next"/> leads to from <paramref name="from"/>, which is included.</summary>
        private static HashSet<Elsa3Activity> Reach(Elsa3Activity from, Func<Elsa3Activity, IEnumerable<Elsa3Activity>> next)
        {
            var reached = new HashSet<Elsa3Activity>(ReferenceEqualityComparer.Instance) { from };
            var pending = new Queue<Elsa3Activity>([from]);
            while (pending.TryDequeue(out var node))
            {
                foreach (var following in next(node).Where(reached.Add))
                    pending.Enqueue(following);
            }

            return reached;
        }

        private static void Walk(Elsa3Activity entry, List<Edge> edges, Dictionary<Elsa3Activity, int> state, HashSet<Edge> back)
        {
            const int onStack = 1, done = 2;
            if (state.ContainsKey(entry))
                return;

            var stack = new Stack<(Elsa3Activity Node, int Next)>();
            state[entry] = onStack;
            stack.Push((entry, 0));
            while (stack.TryPop(out var frame))
            {
                var outgoing = edges.Where(edge => ReferenceEquals(edge.Source, frame.Node)).ToArray();
                if (frame.Next >= outgoing.Length)
                {
                    state[frame.Node] = done;
                    continue;
                }

                stack.Push((frame.Node, frame.Next + 1));
                var edge = outgoing[frame.Next];
                switch (state.GetValueOrDefault(edge.Target))
                {
                    case onStack:
                        back.Add(edge);
                        break;
                    case 0:
                        state[edge.Target] = onStack;
                        stack.Push((edge.Target, 0));
                        break;
                }
            }
        }

        // ── Stage 5: joins (G-4, G-5, R-6) ───────────────────────────────────────────────────────────────────────

        /// <summary>Refuses each join Elsa 4 cannot run alike, and returns the first-wins joins that become a Parallel.</summary>
        private List<(Elsa3Activity Join, IReadOnlyList<IReadOnlyList<Elsa3Activity>> Branches)> CheckJoins(List<Edge> edges, List<Edge> forward)
        {
            var races = new List<(Elsa3Activity Join, IReadOnlyList<IReadOnlyList<Elsa3Activity>> Branches)>();
            foreach (var join in _children.Where(child => Construct(child) == Elsa3GraphConstructKind.Join))
            {
                var joinPlan = plan.Find(join)!;
                var inbound = forward.Where(edge => ReferenceEquals(edge.Target, join)).ToArray();
                var mode = ReadJoinMode(joinPlan);
                if (mode is null)
                {
                    JoinError(joinPlan, $"Join '{NodeId(join)}' has a mode that is not one of the fixed values WaitAll, WaitAllActive or WaitAny: an expression gives it, or its text is none of the three. The conversion needs to know the mode to convert the join.",
                        "In Elsa 3, set the join's mode to WaitAll, WaitAllActive or WaitAny as a fixed value, and run the migration again.");
                    continue;
                }

                switch (mode)
                {
                    case JoinMode.WaitAny when ConcurrentPair(forward, join, inbound):
                        var branches = StraightBranches(edges, join);
                        if (branches?.All(branch => branch.Any(node => Elsa3FirstBranchWins.Waits(plan, node))) == true)
                            races.Add((join, branches));
                        else if (branches?.All(branch => branch.Count == 1 && Elsa3FirstBranchWins.AllRun(plan, branch)) != true)
                            JoinError(joinPlan,
                                $"Join '{NodeId(join)}' goes on with the first branch that arrives and cancels the others. That converts only when the branches start at one point and lead straight to the join, and either each waits for something on the way or each is one activity that never waits.",
                                "In Elsa 3, let every branch start at the same activity or fork, hold a waiting activity (an event or a delay, for example), and reach the join without a decision, a loop or a connection from elsewhere: put a decision after the join, or inside an If. Or set the join to WaitAll or WaitAllActive. Then run the migration again.");
                        break;
                    case JoinMode.WaitAll when !AllBranchesRun(forward, join, inbound):
                        JoinError(joinPlan,
                            $"Join '{NodeId(join)}' waits for all branches, but not every branch provably runs. Elsa 3 skips the join when one does not; Elsa 4 continues with the branches that ran.",
                            "Use WaitAllActive, or make every branch into the join unconditional, before converting.");
                        break;
                }
            }

            return races;
        }

        /// <summary>
        /// The activities of each branch into <paramref name="join"/>, in order, or null when the branches do not start
        /// together at one point or do not all lead straight to the join.
        /// </summary>
        private IReadOnlyList<IReadOnlyList<Elsa3Activity>>? StraightBranches(List<Edge> edges, Elsa3Activity join)
        {
            var branches = new List<IReadOnlyList<Elsa3Activity>>();
            var origins = new HashSet<(Elsa3Activity, string)>();
            foreach (var arrival in edges.Where(edge => ReferenceEquals(edge.Target, join)))
            {
                var activities = new List<Elsa3Activity>();
                var first = arrival;
                while (LeadsStraightOn(edges, first.Source) && edges.Where(edge => ReferenceEquals(edge.Target, first.Source)).ToArray() is [var inbound])
                {
                    activities.Insert(0, first.Source);
                    first = inbound;
                }

                branches.Add(activities);
                origins.Add((first.Source, Construct(first.Source) == Elsa3GraphConstructKind.Fork ? string.Empty : first.Port));
            }

            return origins.Count == 1 && branches.All(branch => branch.Count > 0) ? branches : null;
        }

        private bool LeadsStraightOn(List<Edge> edges, Elsa3Activity node) =>
            OnlyWayOn(edges, node) is not null && !StartsRuns(node) && !Elsa3FirstBranchWins.BreaksOut(node);

        /// <summary>Moves <paramref name="branches"/> into a Parallel in the place of <paramref name="join"/> and connects that instead.</summary>
        private async ValueTask ReplaceJoinAsync(Elsa3Activity join, IReadOnlyList<IReadOnlyList<Elsa3Activity>> branches, List<Edge> edges,
            Elsa3ActivityResolver resolver, CancellationToken cancellationToken)
        {
            if (await Elsa3FirstBranchWins.ReplaceJoinAsync(plan, flowchart, plan.Find(join)!, branches, resolver, cancellationToken) is not { } parallel)
            {
                _failed = true;
                return;
            }

            var moved = branches.SelectMany(branch => branch).ToHashSet();
            edges.RemoveAll(edge => moved.Contains(edge.Source));
            for (var index = 0; index < edges.Count; index++)
            {
                if (moved.Contains(edges[index].Target))
                    edges[index] = edges[index] with { Target = parallel };
                else if (ReferenceEquals(edges[index].Source, join))
                    edges[index] = edges[index] with { Source = parallel };
            }

            _children[_children.IndexOf(join)] = parallel;
            _children.RemoveAll(moved.Contains);
        }

        private void JoinError(Elsa3NodePlan joinPlan, string message, string guidance) =>
            Error(GraphJoinUnsupported, joinPlan.JsonPath, joinPlan.Node, message, guidance);

        /// <summary>The join's mode (Elsa 3 default WaitAny); null when an expression sets it.</summary>
        private static JoinMode? ReadJoinMode(Elsa3NodePlan join)
        {
            if (join.GraphConstructSetting is not { } setting || !Elsa3TypedValues.IsBound(setting))
                return JoinMode.WaitAny;
            if (!Elsa3TypedValues.TryGetLiteral(setting, out var literal) || literal is null)
                return null;
            if (Enum.TryParse<JoinMode>(literal.Trim(), ignoreCase: true, out var named) && Enum.IsDefined(named) && !int.TryParse(literal, out _))
                return named;
            // Elsa 3 FlowJoinMode: WaitAll = 0, WaitAllActive = 1, WaitAny = 2.
            return int.TryParse(literal.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number is >= 0 and <= 2
                ? (JoinMode)number
                : null;
        }

        /// <summary>
        /// Fan-out groups: connections one completion follows together. A fork's branches, or two or more connections
        /// on the same port of one node. Different ports of a node are alternatives, not fan-out.
        /// </summary>
        private IEnumerable<Edge[]> FanOutGroups(List<Edge> forward) =>
            forward
                .GroupBy(edge => (edge.Source, Port: Construct(edge.Source) == Elsa3GraphConstructKind.Fork ? string.Empty : edge.Port))
                .Select(group => group.ToArray())
                .Where(group => group.Length > 1);

        /// <summary>Whether two inbound connections of <paramref name="join"/> can be live at the same time (conservative).</summary>
        private bool ConcurrentPair(List<Edge> forward, Elsa3Activity join, IReadOnlyList<Edge> inbound)
        {
            if (inbound.Count < 2)
                return false;
            foreach (var group in FanOutGroups(forward))
            {
                var reachedBy = group.Select(lane => InboundReachedBy(forward, lane, join, inbound)).ToArray();
                for (var first = 0; first < reachedBy.Length; first++)
                for (var second = first + 1; second < reachedBy.Length; second++)
                {
                    if (reachedBy[first].Any(a => reachedBy[second].Any(b => !ReferenceEquals(a, b))))
                        return true;
                }
            }

            return false;
        }

        /// <summary>The inbound connections of <paramref name="join"/> reachable through <paramref name="lane"/> without passing the join.</summary>
        private static HashSet<Edge> InboundReachedBy(List<Edge> forward, Edge lane, Elsa3Activity join, IReadOnlyList<Edge> inbound)
        {
            var reached = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
            if (ReferenceEquals(lane.Target, join))
            {
                reached.Add(lane);
                return reached;
            }

            var seen = new HashSet<Elsa3Activity>(ReferenceEqualityComparer.Instance) { lane.Target };
            var pending = new Queue<Elsa3Activity>([lane.Target]);
            while (pending.TryDequeue(out var node))
            {
                foreach (var edge in forward.Where(edge => ReferenceEquals(edge.Source, node)))
                {
                    if (ReferenceEquals(edge.Target, join))
                    {
                        if (inbound.Contains(edge))
                            reached.Add(edge);
                        continue;
                    }

                    if (seen.Add(edge.Target))
                        pending.Enqueue(edge.Target);
                }
            }

            return reached;
        }

        /// <summary>
        /// Whether every inbound connection of a WaitAll join provably runs: one fan-out group reaches each inbound
        /// connection through its own lane of unconditional nodes, each with exactly one outgoing connection that covers
        /// every outcome the node can complete with.
        /// </summary>
        private bool AllBranchesRun(List<Edge> forward, Elsa3Activity join, IReadOnlyList<Edge> inbound)
        {
            // One inbound connection: Elsa 3 runs the join exactly when it is followed, as Elsa 4 does.
            if (inbound.Count < 2)
                return true;
            foreach (var group in FanOutGroups(forward))
            {
                var reached = new List<Edge>();
                foreach (var lane in group)
                {
                    if (FollowUnconditional(forward, lane, join) is not { } edge)
                    {
                        reached.Clear();
                        break;
                    }

                    reached.Add(edge);
                }

                if (reached.Count == inbound.Count &&
                    reached.Distinct(ReferenceEqualityComparer.Instance).Count() == inbound.Count &&
                    inbound.All(edge => reached.Contains(edge)))
                    return true;
            }

            return false;
        }

        /// <summary>The inbound connection of <paramref name="join"/> a lane surely reaches, or null when a node on the way may not continue.</summary>
        private Edge? FollowUnconditional(List<Edge> forward, Edge lane, Elsa3Activity join)
        {
            var edge = lane;
            var seen = new HashSet<Elsa3Activity>(ReferenceEqualityComparer.Instance);
            while (!ReferenceEquals(edge.Target, join))
            {
                if (!seen.Add(edge.Target) || OnlyWayOn(forward, edge.Target) is not { } next)
                    return null;
                edge = next;
            }

            return edge;
        }

        /// <summary>The one connection that leaves <paramref name="node"/>, when every outcome of the node follows it; else null.</summary>
        private Edge? OnlyWayOn(List<Edge> edges, Elsa3Activity node)
        {
            if (Construct(node) is not null || plan.Find(node) is not { Resolved: not null } nodePlan ||
                edges.Where(edge => ReferenceEquals(edge.Source, node)).ToArray() is not [var only] ||
                !StringComparer.Ordinal.Equals(only.Port, Done))
                return null;
            return EmittedOutcomes(nodePlan) is { } emitted &&
                   emitted.Where(outcome => !StringComparer.Ordinal.Equals(outcome, Break)).All(outcome => only.Elsa4Ports.Contains(outcome, StringComparer.Ordinal))
                ? only
                : null;
        }

        // ── Stage 6: collapse constructs (R-5) ───────────────────────────────────────────────────────────────────

        /// <summary>One Elsa 4 connection: source node, Elsa 4 port, target node, and the Elsa 3 connection it came from.</summary>
        private sealed record Elsa4Edge(Elsa3Activity Source, string Port, Elsa3Activity Target, int Index);

        private List<Elsa4Edge> Collapse(List<Edge> edges, ref Elsa3Activity? start)
        {
            var list = edges
                .SelectMany(edge => edge.Elsa4Ports.Select(port => new Elsa4Edge(edge.Source, port, edge.Target, edge.Index)))
                .ToList();
            foreach (var construct in _children.Where(child => Construct(child) is not null))
            {
                var outgoing = list.Where(edge => ReferenceEquals(edge.Source, construct)).ToArray();
                var next = new List<Elsa4Edge>();
                foreach (var edge in list)
                {
                    if (ReferenceEquals(edge.Source, construct))
                        continue;
                    if (!ReferenceEquals(edge.Target, construct))
                    {
                        next.Add(edge);
                        continue;
                    }

                    next.AddRange(outgoing.Select(outbound => edge with { Target = outbound.Target }));
                }

                list = next;
                if (ReferenceEquals(start, construct))
                {
                    var targets = outgoing.Select(edge => edge.Target).Distinct(ReferenceEqualityComparer.Instance).Cast<Elsa3Activity>().ToArray();
                    if (targets.Length == 1)
                        start = targets[0];
                    else
                    {
                        Error(GraphStartAmbiguous, plan.Find(construct)!.JsonPath, construct,
                            $"'{NodeId(construct)}' ({construct.Type}) starts flowchart '{NodeId(flowchart.Node)}' and leads to {targets.Length} activities; an Elsa 4 flowchart starts at exactly one.",
                            "Put one activity first, and branch after it, before converting.");
                        start = null;
                    }
                }
            }

            return list
                .DistinctBy(edge => (edge.Source, edge.Port, edge.Target))
                .ToList();
        }

        /// <summary>
        /// Spec 238's start-path rule: an Elsa 4 run started by a trigger begins at it only when it is the start node or has
        /// no inbound connection. Elsa 3 started at any triggered direct child, so a start trigger something else leads
        /// into is refused here instead of at publish. Placement through nested containers is left to publish preflight.
        /// </summary>
        private void CheckStartTriggers(List<Elsa4Edge> edges, Elsa3Activity? start)
        {
            foreach (var child in _children.Where(child => StartsRuns(child) && !ReferenceEquals(child, start)))
            {
                if (!edges.Any(edge => ReferenceEquals(edge.Target, child)))
                    continue;

                Error(GraphStartTriggerMisplaced, plan.Find(child)!.JsonPath, child,
                    $"'{NodeId(child)}' ({child.Type}) can start the workflow, but another activity leads into it and it is not the start node of flowchart '{NodeId(flowchart.Node)}'. Elsa 4 begins a run at a trigger only where nothing leads into it, or at the start node.",
                    "Move the trigger to an entry position with no incoming connection, or make it a mid-flow wait (clear 'Can start workflow'), before converting.");
            }
        }

        /// <summary>
        /// Whether <paramref name="node"/> is a trigger that can start the workflow. A non-trigger never fires, so its flag
        /// only took part in choosing the start node; an unresolved node already refuses the definition (#6312).
        /// </summary>
        private bool StartsRuns(Elsa3Activity node) =>
            node.CustomProperties?.CanStartWorkflow == true && Construct(node) is null &&
            plan.Find(node) is { Resolved: not null } nodePlan && !Elsa3ActivityNormalizer.IsNonTrigger(nodePlan);

        // ── Stage 7: write the structure fields, remove the constructs ──────────────────────────────────────────

        private void Write(List<Elsa4Edge> edges, Elsa3Activity? start)
        {
            foreach (var construct in _children.Where(child => Construct(child) is not null).ToArray())
            {
                flowchart.Slots.RemoveAll(slot => ReferenceEquals(slot.Child, construct));
                flowchart.Node.Activities?.Remove(construct);
                _children.Remove(construct);
            }

            flowchart.StructureFields[ConnectionsField] = edges
                .Select(edge => new
                {
                    source = new { nodeId = NodeId(edge.Source), port = edge.Port },
                    target = new { nodeId = NodeId(edge.Target), port = (string?)null }
                })
                .ToArray();
            if (start is not null && _children.Count > 0)
                flowchart.StructureFields[StartNodeIdField] = NodeId(start);
        }

        // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────

        private Elsa3GraphConstructKind? Construct(Elsa3Activity node) => plan.Find(node)?.GraphConstruct;

        private string ConnectionPath(int index) => $"{flowchart.JsonPath}.connections[{index}]";

        private string EdgePath(Edge edge) => edge.Index < 0 ? flowchart.JsonPath : ConnectionPath(edge.Index);

        private static string NodeId(Elsa3Activity node) => Elsa3ConversionDiagnostics.NodeId(node);

        private static string Describe(IReadOnlyList<string>? outcomes) =>
            outcomes is null ? "outcomes set by an expression" : outcomes.Count == 0 ? "nothing" : string.Join(", ", outcomes.Select(outcome => $"'{outcome}'"));

        private void Error(string code, string path, Elsa3Activity node, string message, string guidance) =>
            Report(Elsa3MigrationDiagnosticSeverity.Error, code, path, node, message, guidance);

        private void Warning(string code, string path, Elsa3Activity node, string message, string guidance) =>
            Report(Elsa3MigrationDiagnosticSeverity.Warning, code, path, node, message, guidance);

        /// <summary>A diagnostic about one connection: the source node, the connection's path, its target and port (FR-014).</summary>
        private void EdgeError(string code, Edge edge, string message, string guidance) =>
            Report(Elsa3MigrationDiagnosticSeverity.Error, code, EdgePath(edge), edge.Source, message, guidance, ConnectionMetadata(NodeId(edge.Target), edge.Port));

        private void EdgeWarning(string code, Edge edge, string message, string guidance) =>
            Report(Elsa3MigrationDiagnosticSeverity.Warning, code, EdgePath(edge), edge.Source, message, guidance, ConnectionMetadata(NodeId(edge.Target), edge.Port));

        private static Dictionary<string, string> ConnectionMetadata(string? targetNodeId, string port) =>
            new(StringComparer.Ordinal) { ["TargetNodeId"] = targetNodeId ?? string.Empty, ["Port"] = port };

        private void Report(
            Elsa3MigrationDiagnosticSeverity severity,
            string code,
            string path,
            Elsa3Activity node,
            string message,
            string guidance,
            IReadOnlyDictionary<string, string>? extra = null)
        {
            if (severity == Elsa3MigrationDiagnosticSeverity.Error)
                _failed = true;
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ActivityNodeId"] = NodeId(node),
                ["Elsa3Type"] = node.Type ?? string.Empty,
                ["FlowchartNodeId"] = NodeId(flowchart.Node)
            };
            foreach (var (key, value) in extra ?? new Dictionary<string, string>())
                metadata[key] = value;
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(plan, severity, code, message, guidance, path, metadata));
        }
    }
}
