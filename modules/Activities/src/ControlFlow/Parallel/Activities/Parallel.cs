using System.Text.Json;
using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.Parallel.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Runtime.Core.Constants;

namespace Elsa.Activities.Parallel.Activities;

/// <summary>
/// Fork/join composite. Schedules each non-empty branch in its own named child slot and tags the
/// activation with the branch node id. The join completes with <see cref="ActivityOutcomes.Done"/>
/// once enough branches succeed. The default threshold requires all runnable branches.
/// </summary>
/// <remarks>
/// The callbacks store the pending branches and completion counts across turns. A completed
/// branch counts once. When the join completes, the runtime cancels the remaining branches, including
/// those scheduled but not yet started. If the remaining branches cannot satisfy the threshold after
/// a fault, the composite propagates the delivered child fault.
/// </remarks>
[Activity("Elsa.Parallel", Icon = "GitFork")]
[ActivityStructure("elsa.parallel.structure", "1.0.0")]
[ActivityChildSlot(
    "Parallel.Branch",
    "branches",
    "Branches",
    ActivityChildSlotCardinalities.Single,
    CollectionProperty = "branches",
    ChildProperty = "activity",
    LabelProperty = "name",
    SlotNameTemplate = "Parallel.Branch[{name}]")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[EffectFree]
public sealed class Parallel : CompositeActivity, ICompositePublicationValidation
{
    public const string BranchSlotPrefix = "Parallel.Branch[";
    public const string BranchSlotSuffix = "]";
    public const string StructureKind = "elsa.parallel.structure";
    public const string StructureSchemaVersion = "1.0.0";

    /// <summary>Builds the named child slot for a branch from its stable branch name.</summary>
    public static string BranchSlotName(string name) => $"{BranchSlotPrefix}{name}{BranchSlotSuffix}";

    public override IReadOnlyList<string> StartChildren(JsonElement? structure)
    {
        if (structure is not { } json) return [];
        var branches = json.Deserialize<ParallelExecutableStructure>(JsonBaseline.Options) ?? new();
        if (branches.Threshold is { } threshold && threshold >= 1 && threshold <= branches.Branches.Count &&
            branches.Branches.Any(branch => branch.Activity is null))
            throw new CompositeStructureException("A Parallel with a threshold and an empty branch does not run on this host. Remove the empty branch or the threshold.");
        return [];
    }

    void ICompositePublicationValidation.ValidatePublication(CompositePublication publication)
    {
        var compiled = publication.Read<ParallelExecutableStructure>() ?? throw new CompositeStructureException("Parallel requires a compiled structure. Republish the workflow from source.");
        publication.RequireChildren("Parallel", compiled.Branches.Select(branch => (BranchSlotName(branch.Name), branch.Activity)));
    }

    public override void Execute(CompositeContext context)
    {
        var structure = context.Structure<ParallelExecutableStructure>() ?? new();
        var branches = RunnableBranches(structure);
        if (branches.Length == 0)
        {
            context.Complete();
            return;
        }

        foreach (var branch in branches)
        {
            var child = context.Children(BranchSlotName(branch.Name)).Single();
            if (!StringComparer.Ordinal.Equals(branch.Activity, child))
                throw new ControlFlowExecutionException($"Parallel branch '{branch.Name}' does not match its compiled slot.");
            context.Schedule(child, tag: child);
        }

        context.SetState(new JoinState(branches.Select(branch => branch.Activity!).ToList(),
            EffectiveThreshold(structure, branches.Length)));
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var state = context.GetState<JoinState>() ?? throw new InvalidOperationException("Missing Parallel join state.");
        var mutation = context as ICompositeCompletionMutation;
        if ((state.Joined && mutation?.AllowsRepeatedCompletion != true) || !Settle(state, child.Child, child.Tag)) return;
        if (child.Faulted) state.Faulted++;
        else state.Succeeded++;

        if (state.Succeeded >= state.Threshold)
        {
            state.Joined = true;
            context.SetState(state);
            if (mutation?.AllowsRepeatedCompletion == true) mutation.ReportCompletionWithoutEndingActivation();
            else context.Complete();
            return;
        }

        context.SetState(state);
        if (state.Faulted > 0 && state.Pending.Count == 0) context.Complete();
    }

    public override void OnChildFaulted(CompositeContext context, ChildFaulted child)
    {
        var state = context.GetState<JoinState>() ?? throw new InvalidOperationException("Missing Parallel join state.");
        if (state.Joined || !Settle(state, child.Child, child.Tag)) return;
        state.Faulted++;
        context.SetState(state);
        if (state.Pending.Count + state.Succeeded < state.Threshold) context.PropagateChildFault(child);
    }

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child)
    {
        var current = state?.Deserialize<JoinState>(JsonBaseline.Options);
        // Retry changes the engine's frame. The obligation remains the same branch until it settles.
        return current is { Joined: false } && StringComparer.Ordinal.Equals(child.Child, child.Tag) &&
            current.Pending.Count(pending => StringComparer.Ordinal.Equals(pending, child.Child)) == 1 ? state : null;
    }

    public override StructureMigration MigrateStructure(StructureMove move)
    {
        var before = move.From<ParallelExecutableStructure>() ?? new();
        var after = move.To<ParallelExecutableStructure>() ?? new();
        var previous = RunnableBranches(before);
        var next = RunnableBranches(after);
        if (EffectiveThreshold(before, previous.Length) == EffectiveThreshold(after, next.Length) &&
            previous.Select(branch => branch.Activity).Order(StringComparer.Ordinal)
                .SequenceEqual(next.Select(branch => branch.Activity).Order(StringComparer.Ordinal), StringComparer.Ordinal))
            return new(move.State);
        return base.MigrateStructure(move);
    }

    private static ParallelExecutableBranch[] RunnableBranches(ParallelExecutableStructure structure) =>
        structure.Branches.Where(branch => branch.Activity is not null).ToArray();

    private static int EffectiveThreshold(ParallelExecutableStructure structure, int runnable) =>
        structure.Threshold is { } configured && configured >= 1 && configured <= runnable ? configured : runnable;

    private static bool Settle(JoinState state, string child, string? tag) =>
        StringComparer.Ordinal.Equals(child, tag) && state.Pending.Remove(child);

    private sealed record JoinState(List<string> Pending, int Threshold)
    {
        public int Succeeded { get; set; }
        public int Faulted { get; set; }
        public bool Joined { get; set; }
    }
}
