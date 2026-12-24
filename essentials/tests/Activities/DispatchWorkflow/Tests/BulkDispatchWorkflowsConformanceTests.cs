extern alias ActivityKit;

using System.Globalization;
using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.DispatchWorkflow.Runtime.Models;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using BulkActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.BulkDispatchWorkflows;
using Contract = global::Elsa.Activities;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.DispatchWorkflow.Tests;

public sealed class BulkDispatchWorkflowsConformanceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Bulk_dispatch_replays_the_window_and_routes_each_item_once(bool retryFailedItems)
    {
        const int window = BulkDispatchWorkflowsConstants.Window;
        var items = Enumerable.Range(0, window + 1).Select(index => new { index }).ToArray();
        var inputs = new Kit.CompositeInputs(new Dictionary<string, IReadOnlyList<string>>
        {
            [BulkDispatchWorkflowsConstants.DispatchSlotName] = ["dispatch"],
            [BulkDispatchWorkflowsConstants.ChildCompletedSlotName] = ["completed"],
            [BulkDispatchWorkflowsConstants.ChildFaultedSlotName] = ["faulted"]
        }, new Dictionary<string, JsonElement>
        {
            [nameof(BulkActivity.Items)] = JsonSerializer.SerializeToElement(items),
            [nameof(BulkActivity.RetryFailedItems)] = JsonSerializer.SerializeToElement(retryFailedItems)
        }, JsonSerializer.SerializeToElement(new BulkDispatchWorkflowsExecutableStructure("dispatch", "completed", "faulted"),
            JsonSerializerOptions.Web));

        var services = new ServiceCollection();
        new DispatchWorkflowDesignFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var registration = Assert.Single(provider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == typeof(BulkActivity));
        var context = new Contract.ActivityExecutionContext("run", "bulk", "-", 0, "effect");
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<BulkActivity>(
            () => (BulkActivity)ActivatorUtilities.CreateInstance(provider, registration.ActivityType), run =>
            {
                Assert.Null(run.StartComposite(context, inputs));
                Assert.Equal(window, run.Running.Count);
                Assert.DoesNotContain(run.Running, child => child.Tag == Tag(window));
                var first = Assert.Single(run.Running, child => child.Tag == "0");
                Assert.NotNull(run.PrepareRetry(first));
                Assert.Null(run.PrepareRetry(first with { Tag = "3" }));

                // Complete the opened window in reverse order, then drain the item admitted by its first completion.
                foreach (var index in Enumerable.Range(0, window).Reverse().Append(window))
                {
                    var tag = Tag(index);
                    var dispatch = Assert.Single(run.Running, child => child.Tag == tag);
                    Assert.Equal("dispatch", dispatch.Child);
                    AssertItem(dispatch, index);
                    var childFaulted = index == 7;
                    Assert.Null(run.CompleteChild(context, inputs,
                        Completed(dispatch, childFaulted ? DispatchWorkflowOutcomes.Faulted : DispatchWorkflowOutcomes.Completed)));
                    var callback = Assert.Single(run.Running, child => child.Tag == tag);
                    Assert.Equal(childFaulted ? "faulted" : "completed", callback.Child);
                    AssertItem(callback, index);
                    Assert.Null(run.PrepareRetry(dispatch));

                    var result = run.CompleteChild(context, inputs, Completed(callback, "Done"));
                    if (index == window - 1)
                    {
                        Assert.Equal(window, run.Running.Count);
                        Assert.Contains(run.Running, child => child.Tag == Tag(window));
                    }
                    if (index != window) Assert.Null(result);
                    else Assert.Equal("Done", result?.Outcome);
                }

                Assert.Empty(run.Running);
                return Task.CompletedTask;
            }));
    }

    private static void AssertItem(Contract.ChildActivation child, int index)
    {
        Assert.Equal(index, child.Variables[BulkDispatchWorkflowsConstants.CurrentIndexVariableName].GetInt32());
        Assert.Equal(index, child.Variables[BulkDispatchWorkflowsConstants.CurrentItemVariableName].GetProperty("index").GetInt32());
    }

    private static string Tag(int index) => index.ToString(CultureInfo.InvariantCulture);

    private static Contract.ChildCompleted Completed(Contract.ChildActivation child, string outcome) =>
        new(child.Activation, child.Child, outcome, null, child.Tag);
}
