extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.Parallel.Internal;
using Elsa.Activities.Parallel.Models;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Parallel.Activities;

/// <summary>
/// Fork/join composite. Schedules each non-empty branch in its own named child slot and tags the
/// activation with the branch node id. The join completes with <see cref="ActivityOutcomes.Done"/>
/// once enough branches succeed. The default threshold requires all runnable branches.
/// </summary>
/// <remarks>
/// The registered callbacks store the pending branches and completion counts across turns. A completed
/// branch counts once. When the join completes, the runtime cancels the remaining branches, including
/// those scheduled but not yet started. If the remaining branches cannot satisfy the threshold after
/// a fault, the composite propagates the delivered child fault.
/// </remarks>
[Activity(TypeKey, Icon = Icon)]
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
[Contracts.EffectFree]
// The join is decided from the durable branch states, where a superseded branch does not count and its successor's
// completion counts as that branch's success, so a rescheduled faulted branch can rejoin a deferred join (#3135).
public sealed class Parallel(IActivityExecutionStateStore? activityExecutionStateStore = null) : Contracts.CompositeActivity, Contracts.ICompositePublicationValidation, IActivity, IActivityResult<ActivityUnit>, IRuntimeActivityChildFaultHandler, IRuntimeAcceptsRescheduledFaultedChild
{
    private const string TypeKey = "Elsa.Parallel";
    private const string Icon = "GitFork";

    public const string BranchSlotPrefix = "Parallel.Branch[";
    public const string BranchSlotSuffix = "]";
    public const string StructureKind = "elsa.parallel.structure";
    public const string StructureSchemaVersion = "1.0.0";

    internal static Contracts.ActivityRegistration Register()
    {
        var type = typeof(Parallel);
        var unit = TypeReferenceFactory.FromClrType(typeof(ActivityUnit), TypeAliasConvention.CanonicalAlias);
        var branches = new Contracts.ActivitySlotDescriptor("Parallel.Branch", ActivityChildSlotCardinalities.Single, "branches", "Branches")
        {
            CollectionProperty = "branches",
            ChildProperty = "activity",
            LabelProperty = "name",
            SlotNameTemplate = "Parallel.Branch[{name}]"
        };
        var descriptor = new Contracts.ActivityDescriptor(TypeKey, ActivityTypeMetadata.GetRegisteredVersion(type),
            Contracts.ActivityKind.Composite, [], [], [], [branches], new(StructureKind, StructureSchemaVersion),
            IsTrigger: false, Contracts.SideEffectProfile.ReplaySafe, EffectFree: true, WaitsOnTimerOnly: false, Background: null,
            new Contracts.ActivityPresentation(nameof(Parallel), Icon: Icon))
        {
            Result = new Contracts.ActivityResultDescriptor(unit.Alias, unit.CollectionKind.ToString())
        };
        return new(type, descriptor, static scope => new Parallel(scope.GetService<IActivityExecutionStateStore>()));
    }

    /// <summary>Builds the named child slot for a branch from its stable branch name.</summary>
    public static string BranchSlotName(string name) => $"{BranchSlotPrefix}{name}{BranchSlotSuffix}";

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("Parallel must be invoked through its structural callbacks.");

    public override IReadOnlyList<string> StartChildren(JsonElement? structure)
    {
        if (structure is not { } json) return [];
        var branches = json.Deserialize<ParallelExecutableStructure>(StateJson) ?? new();
        if (branches.Threshold is { } threshold && threshold >= 1 && threshold <= branches.Branches.Count &&
            branches.Branches.Any(branch => branch.Activity is null))
            throw new Contracts.CompositeStructureException("A Parallel with a threshold and an empty branch does not run on this host. Remove the empty branch or the threshold.");
        return [];
    }

    void Contracts.ICompositePublicationValidation.ValidatePublication(Contracts.CompositePublication publication)
    {
        var compiled = publication.Read<ParallelExecutableStructure>() ?? throw new Contracts.CompositeStructureException("Parallel requires a compiled structure. Republish the workflow from source.");
        publication.RequireChildren("Parallel", compiled.Branches.Select(branch => (BranchSlotName(branch.Name), branch.Activity)));
    }

    public override void Execute(Contracts.CompositeContext context)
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

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var state = context.GetState<JoinState>() ?? throw new InvalidOperationException("Missing Parallel join state.");
        var mutation = context as Contracts.ICompositeCompletionMutation;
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

    public override void OnChildFaulted(Contracts.CompositeContext context, Contracts.ChildFaulted child)
    {
        var state = context.GetState<JoinState>() ?? throw new InvalidOperationException("Missing Parallel join state.");
        if (state.Joined || !Settle(state, child.Child, child.Tag)) return;
        state.Faulted++;
        context.SetState(state);
        if (state.Pending.Count + state.Succeeded < state.Threshold) context.PropagateChildFault(child);
    }

    public override JsonElement? PrepareRetry(JsonElement? state, Contracts.ChildActivation child)
    {
        var current = state?.Deserialize<JoinState>(StateJson);
        // Retry changes the engine's frame. The obligation remains the same branch until it settles.
        return current is { Joined: false } && StringComparer.Ordinal.Equals(child.Child, child.Tag) &&
            current.Pending.Count(pending => StringComparer.Ordinal.Equals(pending, child.Child)) == 1 ? state : null;
    }

    public override Contracts.StructureMigration MigrateStructure(Contracts.StructureMove move)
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

    private static readonly JsonSerializerOptions StateJson = new(JsonSerializerDefaults.Web);

    private sealed record JoinState(List<string> Pending, int Threshold)
    {
        public int Succeeded { get; set; }
        public int Faulted { get; set; }
        public bool Joined { get; set; }
    }

    public async ValueTask<RuntimeStructuralContinuation> OnChildFaultedAsync(ActivityChildFaultedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var runtimeContext = RequireRuntimeContext(context.ParentContext);
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(ParallelNavigator.From);

        if (!navigator.IsBranch(context.FaultedChildExecutableNodeId))
            throw new ControlFlowExecutionException($"Faulted child executable node '{context.FaultedChildExecutableNodeId}' is not a Parallel branch.");

        return await ApplyJoinDecisionAsync(runtimeContext, navigator);
    }

    /// <summary>
    /// Evaluates the fault-aware join from the durable branch states and applies the decision: complete with
    /// <see cref="ActivityOutcomes.Done"/> once enough branches have <c>Completed</c>, fault the composite
    /// when too many branches reached a terminal non-success state for the success threshold to ever be met
    /// (#308), or defer while branches are still running. The retained legacy fault callback uses this
    /// check against the activity-execution store.
    /// </summary>
    private async ValueTask<RuntimeStructuralContinuation> ApplyJoinDecisionAsync(IRuntimeActivityExecutionContext runtimeContext, ParallelNavigator navigator)
    {
        var compositeExecutionId = runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId;
        var (completed, terminalNonSuccess) = await CountBranchesAsync(runtimeContext, navigator, compositeExecutionId);
        var runnable = navigator.RunnableBranches.Count;
        var threshold = navigator.EffectiveThreshold;

        // Enough branches have succeeded: the join is satisfied.
        if (completed >= threshold)
        {
            return RuntimeStructuralContinuation.Complete();
        }

        // The remaining branches can no longer carry the join to its success threshold, so it can never
        // complete: return a fault decision that the engine records as a composite incident rather
        // than leaving it Running forever (#308).
        if (runnable - terminalNonSuccess < threshold)
            return RuntimeStructuralContinuation.Faulted(new ActivityFault(
                "parallel.join.unsatisfied",
                $"Parallel join can no longer be satisfied: {terminalNonSuccess} of {runnable} branch(es) reached a terminal non-success state, leaving fewer than the required {threshold} successful branch(es)."));

        // More branches are still running; wait for them.
        return RuntimeStructuralContinuation.Defer;
    }

    /// <summary>
    /// Counts the distinct branch nodes of this composite by terminal disposition, by reading the durable
    /// activity-execution store: how many <c>Completed</c> (success) and how many reached a terminal
    /// non-success state (<c>Faulted</c>/<c>Cancelled</c>). Grouping by node guards against any branch
    /// contributing more than once; a branch that has any <c>Completed</c> state counts as a success.
    /// </summary>
    private async ValueTask<(int Completed, int TerminalNonSuccess)> CountBranchesAsync(
        IRuntimeActivityExecutionContext runtimeContext,
        ParallelNavigator navigator,
        string compositeExecutionId)
    {
        // Read only this composite's direct children rather than every activity-execution state in the workflow: the join
        // fires once per branch-completion/fault event, so a whole-workflow list here made the join O(branches × workflow
        // states) — effectively quadratic on wide/large workflows (#514/#413 item 3). The parent-scoped read returns exactly
        // the ParentActivityExecutionId == compositeExecutionId subset; the branch/grouping filters stay here.
        var store = activityExecutionStateStore ?? throw new InvalidOperationException("The legacy Parallel callback requires an activity state store.");
        var states = await store.ListAllByParentAsync(runtimeContext.WorkflowExecutionId, compositeExecutionId, runtimeContext.CancellationToken);

        var branchGroups = states
            .Where(state => navigator.IsBranch(state.Execution.ExecutableNodeId))
            .GroupBy(state => state.Execution.ExecutableNodeId, StringComparer.Ordinal);

        var completed = 0;
        var terminalNonSuccess = 0;
        foreach (var branchGroup in branchGroups)
        {
            var statuses = branchGroup.Select(state => state.Status).ToArray();
            if (statuses.Contains(ActivityExecutionStatus.Completed))
                completed++;
            else if (statuses.Any(IsTerminalNonSuccess))
                terminalNonSuccess++;
        }

        return (completed, terminalNonSuccess);
    }

    private static bool IsTerminalNonSuccess(ActivityExecutionStatus status) =>
        status is ActivityExecutionStatus.Faulted or ActivityExecutionStatus.Cancelled;

    private static IRuntimeActivityExecutionContext RequireRuntimeContext(IActivityExecutionContext context)
    {
        if (context is IRuntimeActivityExecutionContext runtimeContext)
            return runtimeContext;

        throw new ControlFlowExecutionException("Parallel requires an Elsa runtime activity execution context.");
    }
}
