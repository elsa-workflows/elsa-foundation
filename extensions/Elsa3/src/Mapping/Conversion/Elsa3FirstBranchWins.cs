using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Mapping.Resolution;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// Branches that run together and of which the first to finish decides. Elsa 3 cancelled only a branch that was already
/// waiting; one whose turn had not come still ran (3.6.3 runs activities from a queue). So branches that all wait become
/// an Elsa 4 Parallel with a threshold of one, which cancels the others, and branches of one activity that never waits
/// all run. Where some wait and some do not, the engines differ.
/// </summary>
internal static class Elsa3FirstBranchWins
{
    private const string ParallelType = "Elsa.Parallel";
    private const string SequenceType = "Elsa.Sequence";
    private const string DelayType = "Elsa.Delay";
    private const string SendHttpRequestType = "Elsa.SendHttpRequest";
    private const string BreakType = "Elsa.Break";
    private const string BranchSlot = "Parallel.Branch";
    private const string ActivitiesSlot = "Sequence.Activities";
    private const string Threshold = "threshold";

    /// <summary>
    /// Elsa 3 activities that finish in the same burst of execution. SendHttpRequest does not when runAsynchronously is on;
    /// Elsa 3 ignored that setting on the others.
    /// </summary>
    private static readonly HashSet<string> ImmediateTypes = new(StringComparer.Ordinal)
    {
        "Elsa.WriteLine", "Elsa.Log", "Elsa.SetVariable", "Elsa.SetOutput", "Elsa.SetName", "Elsa.Correlate",
        "Elsa.RunJavaScript", "Elsa.PublishEvent", SendHttpRequestType, "Elsa.WriteHttpResponse"
    };

    private static readonly HashSet<string> LoopTypes = new(StringComparer.Ordinal) { "Elsa.While", "Elsa.DoWhile", "Elsa.For", "Elsa.ForEach", "Elsa.ParallelForEach" };

    /// <summary>Whether <paramref name="node"/> certainly waits: a delay, a trigger in the middle of the workflow, or a Sequence that holds one.</summary>
    public static bool Waits(Elsa3ConversionPlan plan, Elsa3Activity node)
    {
        if (plan.Find(node) is not { Resolved: { } resolved, SynthesizedFrom: null } nodePlan)
            return false;
        return resolved.ActivityTypeKey switch
        {
            DelayType => true,
            SequenceType => node.Activities?.Any(child => Waits(plan, child)) == true,
            _ => !Elsa3ActivityNormalizer.IsNonTrigger(nodePlan)
        };
    }

    /// <summary>
    /// Whether Elsa 3 ran every one of <paramref name="branches"/>, whichever finished first: each is one activity that
    /// never waits, and a failure ends the workflow.
    /// </summary>
    public static bool AllRun(Elsa3ConversionPlan plan, IEnumerable<Elsa3Activity> branches) =>
        plan.IncidentStrategy != IncidentStrategyBuiltIns.ContinueWithIncidentsReference &&
        branches.All(node => ImmediateTypes.Contains(node.Type) && !(node.Type == SendHttpRequestType && node.CustomProperties?.RunAsynchronously == true));

    /// <summary>Whether <paramref name="node"/> holds a Break for a loop around it; a Parallel would stop that Break.</summary>
    public static bool BreaksOut(Elsa3Activity node) =>
        StringComparer.Ordinal.Equals(node.Type, BreakType) ||
        !LoopTypes.Contains(node.Type) && node.Activities?.Any(BreaksOut) == true;

    /// <summary>Settles each Fork that goes on with its first branch: it waits for all when Elsa 3 ran all, and warns when a branch may finish without waiting.</summary>
    public static void SettleForks(Elsa3ConversionPlan plan)
    {
        foreach (var fork in plan.Nodes.Values.Where(node => node.Resolved?.ActivityTypeKey == ParallelType && node.StructureFields.GetValueOrDefault(Threshold) is 1))
        {
            var branches = fork.Slots.Where(slot => slot.SlotName == BranchSlot && slot.Child is not null).Select(slot => slot.Child!).ToArray();
            if (branches.Length < 2 || branches.All(branch => Waits(plan, branch)))
                continue;
            if (AllRun(plan, branches))
            {
                fork.StructureFields[Threshold] = null;
                continue;
            }

            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.Warning(plan, fork, Elsa3ActivityDiagnosticCodes.ForkWaitAnyCancellation,
                "This Fork goes on when its first branch finishes, and a branch can finish without waiting for anything. Elsa 3 then still ran the branches whose turn had not come; Elsa 4 cancels them, so their activities may not run.",
                "No action is needed when every branch waits (for an event or a delay, for example), or when only the first branch matters. When every branch must run, set the join mode to WaitAll in Elsa 3 and run the migration again."));
        }
    }

    /// <summary>
    /// Puts a Parallel in the place of <paramref name="join"/> in <paramref name="flowchart"/>, under the join's id, and
    /// moves the activities of <paramref name="branches"/> into it.
    /// </summary>
    public static async ValueTask<Elsa3Activity?> ReplaceJoinAsync(Elsa3ConversionPlan plan, Elsa3NodePlan flowchart, Elsa3NodePlan join,
        IReadOnlyList<IReadOnlyList<Elsa3Activity>> branches, Elsa3ActivityResolver resolver, CancellationToken cancellationToken)
    {
        if (await ResolveAsync(ParallelType) is not { } parallelType || await ResolveAsync(SequenceType) is not { } sequenceType)
            return null;

        plan.Nodes.Remove(join.Node);
        var parallel = Add(join.Node.NodeId ?? join.Node.Id, ParallelType, parallelType, flowchart.Node);
        parallel.Node.Name = join.Node.Name;
        parallel.Node.Metadata = join.Node.Metadata;
        parallel.StructureFields[Threshold] = 1;
        for (var index = 0; index < branches.Count; index++)
        {
            var number = index + 1;
            var branch = branches[index] is [var single] ? Move(single, parallel) : Chain(branches[index], number);
            parallel.Slots.Add(new Elsa3SlotChild(BranchSlot, $"Branch {number}", branch));
            parallel.Node.Activities!.Add(branch);
        }

        var place = flowchart.Slots.FindIndex(slot => ReferenceEquals(slot.Child, join.Node));
        flowchart.Slots[place] = flowchart.Slots[place] with { Child = parallel.Node };
        var children = flowchart.Node.Activities!;
        children[children.IndexOf(join.Node)] = parallel.Node;
        return parallel.Node;

        async ValueTask<Elsa3ResolvedActivity?> ResolveAsync(string typeKey)
        {
            var resolution = await resolver.ResolveCatalogTypeKeyAsync(typeKey, cancellationToken);
            if (resolution.Failure is { } failure)
                plan.Diagnostics.Add(Elsa3ConversionDiagnostics.Error(plan, join, failure.Code, failure.Message, failure.Guidance));
            return resolution.Activity;
        }

        Elsa3Activity Chain(IReadOnlyList<Elsa3Activity> activities, int number)
        {
            var sequence = Add(UnusedId($"{parallel.Node.NodeId}.branch-{number}"), SequenceType, sequenceType, parallel.Node);
            foreach (var activity in activities)
            {
                sequence.Slots.Add(new Elsa3SlotChild(ActivitiesSlot, null, Move(activity, sequence)));
                sequence.Node.Activities!.Add(activity);
            }

            return sequence.Node;
        }

        string UnusedId(string id)
        {
            var taken = plan.Nodes.Keys.Select(Elsa3ConversionDiagnostics.NodeId).ToHashSet(StringComparer.Ordinal);
            return Enumerable.Range(1, int.MaxValue).Select(attempt => attempt == 1 ? id : $"{id}-{attempt}").First(candidate => !taken.Contains(candidate));
        }

        Elsa3Activity Move(Elsa3Activity activity, Elsa3NodePlan container)
        {
            flowchart.Slots.RemoveAll(slot => ReferenceEquals(slot.Child, activity));
            flowchart.Node.Activities!.Remove(activity);
            plan.Find(activity)!.Parent = container.Node;
            return activity;
        }

        Elsa3NodePlan Add(string nodeId, string type, Elsa3ResolvedActivity resolved, Elsa3Activity parent)
        {
            var node = new Elsa3Activity { Id = nodeId, NodeId = nodeId, Name = nodeId, Type = type, Activities = [] };
            return plan.Nodes[node] = new Elsa3NodePlan(node, join.JsonPath, parent) { Resolved = resolved };
        }
    }
}
