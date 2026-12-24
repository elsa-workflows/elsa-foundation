extern alias ActivityKit;

using System.Text.Json;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Workflows.Runtime.Core.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = global::Elsa.Activities;
using DispatchActivity = Elsa.Activities.DispatchWorkflow.Runtime.Activities.DispatchWorkflow;
using Kit = ActivityKit::Elsa.Activities.Testing;

namespace Elsa.Activities.DispatchWorkflow.Tests;

public sealed class DispatchWorkflowConformanceTests
{
    private static readonly Contract.ActivityExecutionContext Context = new("run", "dispatch", "-", 0, "effect");

    [Theory]
    [InlineData("Finished", "Completed")]
    [InlineData("Faulted", "Faulted")]
    [InlineData("Cancelled", "Cancelled")]
    public Task Waited_dispatch_replays_the_child_result(string status, string outcome) => Check(async run =>
    {
        var suspended = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, suspended.Kind);
        AssertRequest(Assert.IsType<Contract.Wait.Run>(Assert.Single(suspended.Waits!)).Request);

        var payload = JsonSerializer.SerializeToElement(new { runId = "child-1", status, output = new { value = 42 } });
        var completed = await run.ResumeAsync(Context, payload);
        Assert.Equal(Contract.ActivityTransitionKind.Complete, completed.Kind);
        Assert.Equal(outcome, completed.Outcome);
        var result = Assert.IsType<JsonElement>(completed.Result);
        Assert.Equal("child-1", result.GetProperty("childWorkflowExecutionId").GetString());
        Assert.Equal(outcome, result.GetProperty("status").GetString());
        var output = result.GetProperty("output");
        if (status == "Finished") Assert.Equal(42, output.GetProperty("value").GetInt32());
        else Assert.Empty(output.EnumerateObject());
        Assert.Null(completed.Waits);
    });

    [Fact]
    public Task Detached_dispatch_replays_a_single_start_effect() => Check(async run =>
    {
        var completed = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Complete, completed.Kind);
        Assert.Equal("Dispatched", completed.Outcome);
        Assert.Null(completed.Waits);
        var effect = Assert.IsType<Contract.Effect.DetachedRun>(Assert.Single(completed.Effects!));
        Assert.Equal("childWorkflowExecutionId", effect.RunIdResultMember);
        AssertRequest(effect.Request);
    }, waitForCompletion: false);

    [Fact]
    public Task Dispatch_ignores_blanks_around_the_child_target() => Check(async run =>
        AssertRequest(Assert.IsType<Contract.Wait.Run>(Assert.Single((await run.ExecuteAsync(Context)).Waits!)).Request), child: " child ");

    [Fact]
    public Task Dispatch_refuses_an_empty_child_target() => Check(async run =>
    {
        var faulted = await run.ExecuteAsync(Context);
        Assert.Equal(Contract.ActivityTransitionKind.Fault, faulted.Kind);
        Assert.Equal((WorkflowTargetFault.Code, WorkflowTargetFault.NoId()), (faulted.Fault?.Code, faulted.Fault?.Message));
        Assert.Null(faulted.Waits);
        Assert.Null(faulted.Effects);
    }, child: "");

    [Fact]
    public Task Dispatch_refuses_a_result_without_a_child_identity() => Check(async run =>
    {
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, (await run.ExecuteAsync(Context)).Kind);
        var faulted = await run.ResumeAsync(Context, JsonSerializer.SerializeToElement(new { status = "Finished" }));
        Assert.Equal(Contract.ActivityTransitionKind.Fault, faulted.Kind);
        Assert.Equal("dispatch.child-result.invalid", faulted.Fault?.Code);
        Assert.Null(faulted.Waits);
    });

    [Fact]
    public Task Waiting_dispatch_cancels_without_a_second_child_start() => Check(async run =>
    {
        Assert.Equal(Contract.ActivityTransitionKind.Suspend, (await run.ExecuteAsync(Context)).Kind);
        Assert.Null(await run.CancelAsync(Context));
        Assert.Null(run.State);
    });

    private static async Task Check(Func<Kit.ActivityScenarioRun<DispatchActivity>, Task> scenario, bool waitForCompletion = true,
        string child = "child")
    {
        var services = new ServiceCollection();
        new DispatchWorkflowDesignFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredKeyedService<ObjectFactory<Contract.IStatefulActivity>>(typeof(DispatchActivity));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<DispatchActivity>(
            () => Assert.IsType<DispatchActivity>(factory(provider, null)),
            scenario, (activity, _) =>
            {
                activity.WorkflowDefinitionId = child;
                activity.CorrelationId = "order-7";
                activity.WaitForCompletion = waitForCompletion;
                activity.Inputs = new Dictionary<string, JsonElement> { ["item"] = JsonSerializer.SerializeToElement(7) };
            }));
    }

    private static void AssertRequest(Contract.RunRequest request)
    {
        Assert.Equal("child", request.Workflow);
        Assert.Equal("order-7", request.CorrelationId);
        Assert.Equal(7, request.Input!.Value.GetProperty("item").GetInt32());
    }
}
