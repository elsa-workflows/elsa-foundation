using System.Globalization;
using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Activities;

/// <summary>
/// Starts one child workflow per item (spec 1242). For each item of <see cref="Items"/> it runs the authored
/// <c>DispatchWorkflow</c> in its <c>Dispatch</c> slot once, under its own iteration id and with an iteration scope
/// holding <c>currentItem</c> and <c>currentIndex</c>. It routes each pass by the dispatch outcome: <c>Completed</c>
/// runs the <c>ChildCompleted</c> slot, <c>Faulted</c>, <c>Cancelled</c> and <c>DispatchFailed</c> run the
/// <c>ChildFaulted</c> slot, and <c>Dispatched</c> (the node did not wait) ends the pass. At most
/// <see cref="BulkDispatchWorkflowsConstants.Window"/> passes are open at once, and it completes with <c>Done</c> when
/// every pass has ended.
/// </summary>
/// <remarks>
/// <para>
/// Each pass's dispatch is an ordinary <c>DispatchWorkflow</c> activity execution, so dispatch identity, pinning,
/// resume, cancellation, audit and recovery apply unchanged (FR-004).
/// </para>
/// <para>
/// The workflow's incident strategy handles a fault of the Dispatch node or a slot by default. In the kernel, the author
/// can enable <see cref="RetryFailedItems"/> to hold individual faults for operator retry while other passes continue.
/// </para>
/// </remarks>
[RefusesSecretBinding(nameof(Items), SecretBindingRefusalReason.PersistedByActivity)]
[RepeatableCompositeInputs]
[Activity(BulkDispatchWorkflowsConstants.ActivityType, Icon = "Send")]
[Version("1.1.0")]
[ActivityStructure(BulkDispatchWorkflowsConstants.StructureKind, BulkDispatchWorkflowsConstants.StructureSchemaVersion)]
[ActivityChildSlot(BulkDispatchWorkflowsConstants.DispatchSlotName, BulkDispatchWorkflowsConstants.DispatchSlotProperty,
    BulkDispatchWorkflowsConstants.DispatchSlotDisplayName, ActivityChildSlotCardinalities.Single)]
[ActivityChildSlot(BulkDispatchWorkflowsConstants.ChildCompletedSlotName, BulkDispatchWorkflowsConstants.ChildCompletedSlotProperty,
    BulkDispatchWorkflowsConstants.ChildCompletedSlotDisplayName, ActivityChildSlotCardinalities.Single)]
[ActivityChildSlot(BulkDispatchWorkflowsConstants.ChildFaultedSlotName, BulkDispatchWorkflowsConstants.ChildFaultedSlotProperty,
    BulkDispatchWorkflowsConstants.ChildFaultedSlotDisplayName, ActivityChildSlotCardinalities.Single)]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class BulkDispatchWorkflows : CompositeActivity
{
    /// <summary>The items; one child workflow is dispatched per item. Evaluated once, when the activity starts.</summary>
    [ActivityInput(Key = nameof(Items))]
    public object? Items { get; set; }

    [ActivityInput(Key = nameof(RetryFailedItems), DisplayName = "Retry failed items", DefaultValue = "false",
        Description = "Keep faulted item steps pending for an operator to retry while other items continue.")]
    public bool RetryFailedItems { get; set; }

    public override string? IterationOf(JsonElement? state, ChildActivation child) => child.Tag;

    public override void Execute(CompositeContext context)
    {
        var input = context.Input(nameof(Items));
        var count = input switch
        {
            null or { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => 0,
            { ValueKind: JsonValueKind.Array } array => array.GetArrayLength(),
            { } value => throw new InvalidOperationException($"BulkDispatchWorkflows Items input JSON value kind '{value.ValueKind}' is not an array.")
        };
        if (count > BulkDispatchWorkflowsConstants.ItemCap)
        {
            context.Fault(new(BulkDispatchWorkflowsConstants.CapExceededFaultCode, TooManyItems(count)));
            return;
        }

        if (count == 0)
        {
            context.Complete();
            return;
        }

        var layout = context.Structure<BulkDispatchWorkflowsExecutableStructure>()!;
        var opened = Math.Min(count, BulkDispatchWorkflowsConstants.Window);
        var retry = context.Input(nameof(RetryFailedItems)) is { ValueKind: JsonValueKind.True };
        var state = new BulkRun(layout, input!.Value, new(count, opened, [], []), retry);
        context.SetState(state);
        for (var index = 0; index < opened; index++)
            Schedule(context, state, layout.Dispatch!, index);
    }

    public override void OnChildCompleted(CompositeContext context, ChildCompleted child)
    {
        var run = context.GetState<BulkRun>()
            ?? throw new InvalidOperationException("Bulk Dispatch Workflows is missing its committed item state.");
        if (!TryReadPass(run, child.Tag, out var index) || run.Passes.IsEnded(index)) return;
        var passes = run.Passes;

        if (child.Child == run.Layout.Dispatch)
        {
            if (passes.IsRouted(index)) return;
            var outcomes = child.Outcomes ?? [child.Outcome];
            var destination = (child.Faulted ? Slot.None : SelectDestination(outcomes)) switch
            {
                Slot.Completed => run.Layout.ChildCompleted,
                Slot.Faulted => run.Layout.ChildFaulted,
                _ => null
            };
            if (destination is not null)
            {
                context.SetState(run with { Passes = passes.Route(index) });
                Schedule(context, run, destination, index);
                return;
            }
        }
        else if (!passes.IsRouted(index) || child.Child != run.Layout.ChildCompleted && child.Child != run.Layout.ChildFaulted)
            throw new InvalidOperationException($"'{child.Child}' is not an active Bulk Dispatch Workflows slot.");

        passes = passes.End(index);
        if (passes.AllEnded)
        {
            context.Complete();
            return;
        }

        if (passes.Next < passes.Count)
        {
            Schedule(context, run, run.Layout.Dispatch!, passes.Next);
            passes = passes with { Next = passes.Next + 1 };
        }
        context.SetState(run with { Passes = passes });
    }

    public override JsonElement? PrepareRetry(JsonElement? state, ChildActivation child)
    {
        var run = state?.Deserialize<BulkRun>(JsonBaseline.Options);
        if (run is null || !TryReadPass(run, child.Tag, out var index) || run.Passes.IsEnded(index)) return null;
        var target = run.Passes.IsRouted(index)
            ? child.Child == run.Layout.ChildCompleted || child.Child == run.Layout.ChildFaulted
            : child.Child == run.Layout.Dispatch;
        return target && child.Variables.Count == 2 &&
            child.Variables.TryGetValue(BulkDispatchWorkflowsConstants.CurrentItemVariableName, out var item) &&
            JsonElement.DeepEquals(item, run.Items[index]) &&
            child.Variables.TryGetValue(BulkDispatchWorkflowsConstants.CurrentIndexVariableName, out var number) &&
            number.ValueKind is JsonValueKind.Number && number.TryGetInt32(out var savedIndex) && savedIndex == index
            ? state
            : null;
    }

    internal static long? RecoveryPosition(int version, JsonElement state, ChildActivation child)
    {
        if (version != 1 || state.Deserialize<BulkRun>(JsonBaseline.Options) is not { Layout: { }, Passes: { } passes } run ||
            passes.Ended is null || passes.Routed is null || passes.Next < 0 || passes.Next > passes.Count ||
            run.Items.ValueKind != JsonValueKind.Array || run.Items.GetArrayLength() != passes.Count ||
            !TryReadPass(run, child.Tag, out var position) || passes.IsEnded(position) ||
            child.Tag != position.ToString(CultureInfo.InvariantCulture) ||
            !child.Variables.TryGetValue(BulkDispatchWorkflowsConstants.CurrentIndexVariableName, out var index) ||
            index.ValueKind != JsonValueKind.Number || !index.TryGetInt32(out var savedIndex) || savedIndex != position)
            return null;

        var ownsChild = passes.IsRouted(position)
            ? child.Child == run.Layout.ChildCompleted || child.Child == run.Layout.ChildFaulted
            : child.Child == run.Layout.Dispatch;
        return ownsChild ? position : null;
    }

    private static bool TryReadPass(BulkRun run, string? tag, out int index) =>
        int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < run.Passes.Next;

    private static void Schedule(CompositeContext context, BulkRun run, string child, int index)
    {
        var tag = index.ToString(CultureInfo.InvariantCulture);
        var variables = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            [BulkDispatchWorkflowsConstants.CurrentItemVariableName] = run.Items[index],
            [BulkDispatchWorkflowsConstants.CurrentIndexVariableName] = JsonSerializer.SerializeToElement(index)
        };
        if (run.RetryFailedItems) context.ScheduleForRetry(child, tag, variables);
        else context.Schedule(child, tag, variables);
    }

    private static Slot SelectDestination(IReadOnlyCollection<string> outcomes) =>
        outcomes.Contains(DispatchWorkflowOutcomes.Completed, StringComparer.Ordinal) ? Slot.Completed :
        outcomes.Contains(DispatchWorkflowOutcomes.Faulted, StringComparer.Ordinal) ||
            outcomes.Contains(DispatchWorkflowOutcomes.Cancelled, StringComparer.Ordinal) ||
            outcomes.Contains(DispatchWorkflowOutcomes.DispatchFailed, StringComparer.Ordinal) ? Slot.Faulted : Slot.None;

    private sealed record BulkRun(BulkDispatchWorkflowsExecutableStructure Layout, JsonElement Items,
        BulkDispatchPasses Passes, bool RetryFailedItems = false);

    private enum Slot { None, Completed, Faulted }

    private static string TooManyItems(int count) =>
        $"BulkDispatchWorkflows received {count.ToString(CultureInfo.InvariantCulture)} items, more than the cap of " +
        $"{BulkDispatchWorkflowsConstants.ItemCap.ToString(CultureInfo.InvariantCulture)}. Split the items into batches and run one bulk dispatch per batch, for example from a sequential ForEach.";
}
