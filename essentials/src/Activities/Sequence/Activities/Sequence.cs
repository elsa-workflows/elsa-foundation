extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Activities.Sequence.Exceptions;
using Elsa.Activities.Sequence.Internal;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Sequence.Activities;

[Activity("Elsa.Sequence", Icon = "ListTree")]
[ActivityStructure("elsa.sequence.structure", "1.0.0", Mode = "sequence", SupportsScopedVariables = true)]
[ActivityChildSlot("Sequence.Activities", "activities", "Activities", ActivityChildSlotCardinalities.Many)]
[ActivityOutcome(ActivityOutcomes.Done)]
[ActivityOutcome(ActivityOutcomes.Break)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
[Contracts.EffectFree]
[Contracts.ReadsPublishedScopeDeclarations]
// A faulted child leaves the sequence waiting on it (it handles no child faults), and the next step follows from the
// completed node alone, so a rescheduled faulted child's completion continues the sequence (#3135).
public sealed class Sequence : Contracts.CompositeActivity, Contracts.ICompositePublicationValidation, IActivity, IActivityResult<ActivityUnit>, IRuntimeStructuralActivity, IRuntimeActivityChildCompletionHandler, IRuntimeAcceptsRescheduledFaultedChild
{
    public const string ActivitiesSlotName = "Sequence.Activities";
    public const string StructureKind = "elsa.sequence.structure";
    public const string StructureSchemaVersion = "1.0.0";

    ValueTask<ActivityTransition> IActivity.ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("Sequence must be invoked through its structural callbacks.");

    public override IReadOnlyList<string> StartChildren(JsonElement? structure) =>
        structure is { } compiled && compiled.TryGetProperty("activities", out var activities) &&
        activities.ValueKind == JsonValueKind.Array && activities.GetArrayLength() > 0
            ? [activities[0].GetString() ?? throw new JsonException("A sequence step must have a node id.")]
            : [];

    void Contracts.ICompositePublicationValidation.ValidatePublication(Contracts.CompositePublication publication)
    {
        if (publication.Read<Steps>()?.Activities is { } order)
            publication.RequireChildren("Sequence", order.Select(child => (ActivitiesSlotName, (string?)child)));
    }

    public override void Execute(Contracts.CompositeContext context) =>
        ScheduleOrFinish(context, OrderedChildren(context), 0);

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var steps = OrderedChildren(context);
        var current = context.GetState<string>();
        if (!StringComparer.Ordinal.Equals(current, child.Child)) return;
        if ((child.Outcomes ?? [child.Outcome]).Contains(ActivityOutcomes.Break, StringComparer.Ordinal))
        {
            context.Complete(ActivityOutcomes.Break);
            return;
        }
        var index = Array.IndexOf(steps.ToArray(), child.Child);
        if (index < 0) throw new SequenceExecutionException("The completed child is outside the compiled Sequence.");
        ScheduleOrFinish(context, steps, index + 1);
    }

    public override JsonElement? PrepareRetry(JsonElement? state, Contracts.ChildActivation child) =>
        state is { ValueKind: JsonValueKind.String } cursor && StringComparer.Ordinal.Equals(cursor.GetString(), child.Child)
            ? state
            : null;

    public override Contracts.StructureMigration MigrateStructure(Contracts.StructureMove move)
    {
        var before = move.From<Steps>()?.Activities ?? [];
        var after = move.To<Steps>()?.Activities ?? [];
        var current = move.State is { ValueKind: JsonValueKind.String } cursor ? cursor.GetString() : null;
        var active = Array.IndexOf(before, current);
        return active >= 0 && before.Take(active + 1).SequenceEqual(after.Take(active + 1), StringComparer.Ordinal)
            ? new(move.State)
            : base.MigrateStructure(move);
    }

    private static IReadOnlyList<string> OrderedChildren(Contracts.CompositeContext context)
    {
        var slot = context.Children(ActivitiesSlotName);
        if (context.Structure<Steps>()?.Activities is not { } order) return slot;
        if (order.Length != slot.Count || !order.ToHashSet(StringComparer.Ordinal).SetEquals(slot))
            throw new SequenceExecutionException("The compiled Sequence steps must match its child slot exactly.");
        return order;
    }

    private static void ScheduleOrFinish(Contracts.CompositeContext context, IReadOnlyList<string> children, int index)
    {
        if (index >= children.Count)
        {
            context.Complete();
            return;
        }
        var child = children[index];
        context.SetState(child);
        context.Schedule(child);
    }

    private sealed record Steps(string[] Activities);

    public ValueTask<RuntimeStructuralContinuation> ExecuteStructureAsync(IRuntimeActivityExecutionContext runtimeContext)
    {
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(SequenceNavigator.From);
        var firstChild = navigator.SelectFirst();

        if (firstChild is null)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
        }

        runtimeContext.ScheduleChildActivity(
            firstChild.ExecutableNodeId,
            runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId,
            new Dictionary<string, string>
            {
                ["sequence.parentActivityExecutionId"] = runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId,
                ["sequence.targetNodeId"] = firstChild.ExecutableNodeId
            });

        return ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    public ValueTask<RuntimeStructuralContinuation> OnChildCompletedAsync(ActivityChildCompletedContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var runtimeContext = RequireRuntimeContext(context.ParentContext);
        var navigator = runtimeContext.ExecutableNode.GetOrAddRoutingStructure(SequenceNavigator.From);

        // Break propagation (#299): a child that completes with a Break outcome stops the sequence — later
        // steps do not run — and the sequence itself completes with Break, so the outcome bubbles up to the
        // nearest enclosing loop (which ends early). Matched by name so Sequence takes no dependency on the
        // (separate) Break activity module.
        if (context.OutcomeNames.Contains(ActivityOutcomes.Break, StringComparer.Ordinal))
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete(ActivityOutcomes.Break));
        }

        var nextChild = navigator.SelectAfter(context.CompletedChildExecutableNodeId);

        if (nextChild is null)
        {
            return ValueTask.FromResult(RuntimeStructuralContinuation.Complete());
        }

        runtimeContext.ScheduleChildActivity(
            nextChild.ExecutableNodeId,
            context.CompletedChildActivityExecutionId,
            new Dictionary<string, string>
            {
                ["sequence.parentActivityExecutionId"] = runtimeContext.ActivityExecutionState.Execution.ActivityExecutionId,
                ["sequence.completedChildActivityExecutionId"] = context.CompletedChildActivityExecutionId,
                ["sequence.completedChildExecutableNodeId"] = context.CompletedChildExecutableNodeId,
                ["sequence.targetNodeId"] = nextChild.ExecutableNodeId
            });

        return ValueTask.FromResult(RuntimeStructuralContinuation.Defer);
    }

    private static IRuntimeActivityExecutionContext RequireRuntimeContext(IActivityExecutionContext context)
    {
        if (context is IRuntimeActivityExecutionContext runtimeContext)
            return runtimeContext;

        throw new SequenceExecutionException("Sequence requires an Elsa runtime activity execution context.");
    }
}
