extern alias ActivityContracts;

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Activities.DispatchWorkflow.Runtime.Services;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.DispatchWorkflow.Runtime.Activities;

public sealed partial class BulkDispatchWorkflows
{
    public override string? IterationOf(JsonElement? state, Contracts.ChildActivation child) => child.Tag;

    public override void Execute(Contracts.CompositeContext context)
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
        var state = new RegisteredRun(layout, input!.Value, new(count, opened, [], []), retry);
        context.SetState(state);
        for (var index = 0; index < opened; index++)
            Schedule(context, state, layout.Dispatch!, index);
    }

    public override void OnChildCompleted(Contracts.CompositeContext context, Contracts.ChildCompleted child)
    {
        var run = context.GetState<RegisteredRun>()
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

    public override JsonElement? PrepareRetry(JsonElement? state, Contracts.ChildActivation child)
    {
        var run = state?.Deserialize<RegisteredRun>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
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

    internal static void ConfigureRecoveryPosition(IServiceCollection services) =>
        services.AddKeyedSingleton<Func<int, JsonElement, Contracts.ChildActivation, long?>>(typeof(BulkDispatchWorkflows), RecoveryPosition);

    internal static long? RecoveryPosition(int version, JsonElement state, Contracts.ChildActivation child)
    {
        if (version != 1 || state.Deserialize<RegisteredRun>(StateJson) is not { Layout: { }, Passes: { } passes } run ||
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

    private static readonly JsonSerializerOptions StateJson = new(JsonSerializerDefaults.Web);

    private static bool TryReadPass(RegisteredRun run, string? tag, out int index) =>
        int.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out index) && index < run.Passes.Next;

    private static void Schedule(Contracts.CompositeContext context, RegisteredRun run, string child, int index)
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

    private sealed record RegisteredRun(BulkDispatchWorkflowsExecutableStructure Layout, JsonElement Items,
        BulkDispatchWorkflowsState Passes, bool RetryFailedItems = false);
}
