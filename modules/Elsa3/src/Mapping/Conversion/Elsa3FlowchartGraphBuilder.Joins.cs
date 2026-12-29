using System.Globalization;
using System.Text.Json;
using Elsa3.Mapping.ActivityMap;
using Elsa3.Mapping.Resolution;
using Elsa3.Models;
using static Elsa3.Models.Elsa3ActivityDiagnosticCodes;

namespace Elsa3.Mapping.Conversion;

internal static partial class Elsa3FlowchartGraphBuilder
{
    private enum JoinMode { WaitAll, WaitAllActive, WaitAny }

    /// <summary>The joins of the flowchart (spec 239 G-4, G-5, R-6): which convert, which become a Parallel, which are refused.</summary>
    private sealed partial class Graph
    {
        /// <summary>
        /// Refuses each join Elsa 4 cannot run alike, cuts off what follows a join that never runs, and returns the first-wins
        /// joins that become a Parallel.
        /// </summary>
        private List<(Elsa3Activity Join, IReadOnlyList<IReadOnlyList<Elsa3Activity>> Branches)> CheckJoins(List<Edge> edges, List<Edge> forward, Elsa3Activity? start)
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
                    case JoinMode.WaitAny when ConcurrentEdges(forward, join, inbound) is { Count: > 0 } concurrent:
                        // A path that only runs instead of the branches never meets them here.
                        var alternatives = inbound.Except(concurrent).ToArray();
                        var branches = StraightBranches(edges.Except(alternatives).ToList(), join);
                        // The start node must stay an activity of the flowchart itself.
                        var movesStart = ReferenceEquals(join, start) || branches?.Any(branch => branch.Contains(start)) == true;
                        if (!movesStart && alternatives.Length == 0 && branches?.All(branch => branch.Any(node => Elsa3FirstBranchWins.Waits(plan, node))) == true)
                            races.Add((join, branches));
                        else if (branches?.All(branch => branch.Count == 1 && Elsa3FirstBranchWins.AllRun(plan, branch)) != true)
                            JoinError(joinPlan,
                                $"Join '{NodeId(join)}' goes on with the first branch that arrives and cancels the others. That converts only when the branches start at one point and lead straight to the join, and either each waits for something on the way or each is one activity that never waits. The workflow must start before the branches.",
                                "In Elsa 3, let every branch start at the same activity or fork, hold a waiting activity (an event or a delay, for example), and reach the join without a decision, a loop or a connection from elsewhere: put a decision after the join, or inside an If. Clear 'Can start workflow' on the join and on the activities of its branches. Or set the join to WaitAll or WaitAllActive. Then run the migration again.");
                        break;
                    case JoinMode.WaitAll when edges.Count == forward.Count && NeverRuns(forward, join):
                        foreach (var edge in edges.Where(edge => ReferenceEquals(edge.Source, join)).ToArray())
                        {
                            EdgeWarning(DeadConnectionRemoved, edge,
                                $"Join '{NodeId(join)}' waits for all of its connections, but a decision before it follows only one way. So Elsa 3 never runs the join or follows connection {edge.Index}; it is removed.",
                                "No action is needed to keep the workflow as it is. If the activities after the join must run, set the join to WaitAllActive in Elsa 3 and run the migration again.");
                            edges.Remove(edge);
                            forward.Remove(edge);
                        }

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

        /// <summary>The inbound connections of <paramref name="join"/> that can be live together with another one (conservative).</summary>
        private HashSet<Edge> ConcurrentEdges(List<Edge> forward, Elsa3Activity join, IReadOnlyList<Edge> inbound)
        {
            var concurrent = new HashSet<Edge>(ReferenceEqualityComparer.Instance);
            if (inbound.Count < 2)
                return concurrent;
            foreach (var group in FanOutGroups(forward))
            {
                var reachedBy = group.Select(lane => InboundReachedBy(forward, lane, join, inbound)).ToArray();
                for (var first = 0; first < reachedBy.Length; first++)
                for (var second = first + 1; second < reachedBy.Length; second++)
                {
                    foreach (var (a, b) in reachedBy[first].SelectMany(a => reachedBy[second], (a, b) => (a, b)))
                    {
                        if (ReferenceEquals(a, b))
                            continue;
                        concurrent.Add(a);
                        concurrent.Add(b);
                    }
                }
            }

            return concurrent;
        }

        /// <summary>
        /// Whether no run can follow every connection into <paramref name="join"/>: one connection needs one outcome of a
        /// decision and another connection needs its other outcome. Holds only for a flowchart without loops.
        /// </summary>
        private bool NeverRuns(List<Edge> forward, Elsa3Activity join) =>
            _children.Where(child => StringComparer.Ordinal.Equals(child.Type, "Elsa.FlowDecision")).Any(decision =>
                forward.Where(edge => ReferenceEquals(edge.Source, decision)).Select(edge => edge.Port).Distinct(StringComparer.Ordinal)
                    .Count(port => NeedsOutcome(forward, join, decision, port)) > 1);

        /// <summary>Whether a connection into <paramref name="join"/> is out of reach without <paramref name="port"/> of <paramref name="decision"/>.</summary>
        private bool NeedsOutcome(List<Edge> forward, Elsa3Activity join, Elsa3Activity decision, string port)
        {
            var others = forward.Where(edge => !(ReferenceEquals(edge.Source, decision) && StringComparer.Ordinal.Equals(edge.Port, port))).ToArray();
            var reached = _children.Where(child => StartsRuns(child) || !forward.Any(edge => ReferenceEquals(edge.Target, child)))
                .ToHashSet<Elsa3Activity>(ReferenceEqualityComparer.Instance);
            var pending = new Queue<Elsa3Activity>(reached);
            while (pending.TryDequeue(out var node))
            {
                foreach (var edge in others.Where(edge => ReferenceEquals(edge.Source, node) && reached.Add(edge.Target)))
                    pending.Enqueue(edge.Target);
            }

            return forward.Any(edge => ReferenceEquals(edge.Target, join) && !(others.Contains(edge) && reached.Contains(edge.Source)));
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
    }
}
