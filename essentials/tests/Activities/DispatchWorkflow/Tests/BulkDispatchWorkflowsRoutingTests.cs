extern alias ActivityKit;

using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Activities.DispatchWorkflow.Runtime.Services;
using Xunit;
using BulkDispatchWorkflowsActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.BulkDispatchWorkflows;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.DispatchWorkflow.Tests;

/// <summary>Outcome routing (spec 1242 FR-006) and the pass bookkeeping that guards the window (FR-005).</summary>
public sealed class BulkDispatchWorkflowsRoutingTests
{
    [Theory]
    [InlineData(DispatchWorkflowOutcomes.Completed, true, "completed")]
    [InlineData(DispatchWorkflowOutcomes.Faulted, true, "faulted")]
    [InlineData(DispatchWorkflowOutcomes.Cancelled, true, "faulted")]
    [InlineData(DispatchWorkflowOutcomes.DispatchFailed, true, "faulted")]
    [InlineData(DispatchWorkflowOutcomes.Dispatched, true, null)]
    [InlineData(DispatchWorkflowOutcomes.Completed, false, null)]
    [InlineData(DispatchWorkflowOutcomes.Cancelled, false, null)]
    public async Task Each_Dispatch_outcome_runs_its_slot_or_ends_the_pass(string outcome, bool hasSlots, string? expectedSlot)
    {
        var completed = hasSlots ? "completed" : null;
        var faulted = hasSlots ? "faulted" : null;
        var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
        {
            [BulkDispatchWorkflowsConstants.DispatchSlotName] = ["dispatch"],
            [BulkDispatchWorkflowsConstants.ChildCompletedSlotName] = completed is null ? [] : [completed],
            [BulkDispatchWorkflowsConstants.ChildFaultedSlotName] = faulted is null ? [] : [faulted]
        }, new Dictionary<string, JsonElement>
        {
            [nameof(BulkDispatchWorkflowsActivity.Items)] = JsonSerializer.SerializeToElement(new[] { "item" })
        }, JsonSerializer.SerializeToElement(new BulkDispatchWorkflowsExecutableStructure("dispatch", completed, faulted),
            JsonSerializerOptions.Web));
        var context = new Contract.ActivityExecutionContext("run", "bulk", "-", 0, "effect");

        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<BulkDispatchWorkflowsActivity>(
            () => new BulkDispatchWorkflowsActivity(), run =>
            {
                Assert.Null(run.StartComposite(context, inputs));
                var dispatch = Assert.Single(run.Running);
                Assert.Equal("dispatch", dispatch.Child);
                Assert.Equal("0", dispatch.Tag);
                Assert.NotNull(run.PrepareRetry(dispatch));
                Assert.Null(run.PrepareRetry(dispatch with { Tag = "other:bulk-dispatch-item:0" }));
                Assert.Null(run.PrepareRetry(dispatch with { Tag = null }));
                var result = run.CompleteChild(context, inputs, new(dispatch.Activation, dispatch.Child, outcome, null, dispatch.Tag));
                if (expectedSlot is not null)
                {
                    Assert.Null(result);
                    var slot = Assert.Single(run.Running);
                    Assert.Equal(expectedSlot, slot.Child);
                    Assert.Equal(dispatch.Tag, slot.Tag);
                    Assert.Equal("item", slot.Variables[BulkDispatchWorkflowsConstants.CurrentItemVariableName].GetString());
                    Assert.Equal(0, slot.Variables[BulkDispatchWorkflowsConstants.CurrentIndexVariableName].GetInt32());
                    result = run.CompleteChild(context, inputs, new(slot.Activation, slot.Child, "Done", null, slot.Tag));
                }

                Assert.Equal("Done", result?.Outcome);
                Assert.Empty(run.Running);
                return Task.CompletedTask;
            }));
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("null", 0)]
    [InlineData("[]", 0)]
    [InlineData(null, BulkDispatchWorkflowsConstants.ItemCap + 1)]
    public async Task Empty_or_oversized_items_end_before_scheduling(string? json, int count)
    {
        var values = new Dictionary<string, JsonElement>();
        if (count > 0)
            values[nameof(BulkDispatchWorkflowsActivity.Items)] = JsonSerializer.SerializeToElement(new int[count]);
        else if (json is not null)
            values[nameof(BulkDispatchWorkflowsActivity.Items)] = JsonSerializer.Deserialize<JsonElement>(json);

        var context = new Contract.ActivityExecutionContext("run", "bulk", "-", 0, "effect");
        var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>(), values);
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<BulkDispatchWorkflowsActivity>(
            () => new BulkDispatchWorkflowsActivity(), run =>
            {
                var result = Assert.IsType<Contract.ActivityTransition>(run.StartComposite(context, inputs));
                if (count == 0)
                {
                    Assert.Equal(Contract.ActivityTransitionKind.Complete, result.Kind);
                    Assert.Equal("Done", result.Outcome);
                }
                else
                {
                    Assert.Equal(Contract.ActivityTransitionKind.Fault, result.Kind);
                    Assert.Equal(BulkDispatchWorkflowsConstants.CapExceededFaultCode, result.Fault?.Code);
                }

                Assert.Empty(run.Running);
                return Task.CompletedTask;
            }));
    }

    [Fact]
    public void Ending_and_routing_a_pass_are_idempotent_and_completion_needs_every_pass()
    {
        var state = new BulkDispatchWorkflowsState(Count: 3, Next: 3, Ended: [], Routed: []);

        state = state.Route(1).Route(1);
        Assert.True(state.IsRouted(1));
        Assert.Equal([1], state.Routed);

        state = state.End(2).End(2).End(0);
        Assert.Equal([0, 2], state.Ended);
        Assert.Equal(1, state.Open);
        Assert.False(state.AllEnded);

        state = state.End(1);
        Assert.True(state.AllEnded);
        Assert.Equal(0, state.Open);
    }
}
