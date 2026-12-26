using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>An item an operator can retry waits for an event and throws when the event arrives.</summary>
public sealed class RetriedItemFaultTests : IDisposable
{
    private readonly ServiceProvider _services = RegisteredParallelTests.Host.BuildServices(SelectiveItemRetryTests.AddRetryableItems);
    private bool _repaired;

    public void Dispose() => _services.Dispose();

    [Fact]
    public async Task An_item_that_throws_after_its_wait_is_held_and_waits_again_when_it_is_retried()
    {
        var workflow = Map("done");
        var held = await FaultAsync(workflow);
        var item = Assert.Single(held.Native.Frames.Values, frame => frame.Intervention is not null);
        Assert.Equal(Contract.ActorStatus.Running, held.Status);
        Assert.Equal(new ActivityFault("exception", "System.TimeoutException: The warehouse did not answer."), item.Intervention!.Fault);
        Assert.Equal("acme.ready", item.RecoveryInputs!["EventName"]!.GetValue<string>());
        Assert.Empty(held.Native.Waits);

        _repaired = true;
        var admitted = await held.DeliverAsync(Open(workflow), SelectiveItemRetryTests.Retry(item, "repair"));
        var waiting = await admitted.ResumeAsync(Open(workflow));
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        Assert.Single(waiting.Native.Waits);

        var finished = await waiting.DeliverAsync(Open(workflow), Ready("again"));
        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
    }

    [Fact]
    public async Task An_operation_id_cannot_be_used_for_another_retry()
    {
        var workflow = Map("done");
        var held = await FaultAsync(workflow);
        var item = Assert.Single(held.Native.Frames.Values, frame => frame.Intervention is not null);
        var admitted = await held.DeliverAsync(Open(workflow), SelectiveItemRetryTests.Retry(item, "repair"));
        var successor = Assert.Single(admitted.Native.Retries!).Value.Successor;

        var other = new NativeRetry("repair", item.Id, item.Intervention!.Id, "another reason");
        var repeated = await admitted.DeliverAsync(Open(workflow), SelectiveItemRetryTests.Retry(item, "repair"),
            new Contract.Message("other", NativeRetry.Kind, JsonSerializer.Serialize(other)));

        AssertRecorded(repeated, $"recovery:repair:Duplicate:{successor}");
        AssertRecorded(repeated, "recovery:repair:Conflict:");
        Assert.Equal(successor, Assert.Single(repeated.Native.Retries!).Value.Successor);
    }

    [Fact]
    public async Task An_item_is_not_retried_on_a_changed_workflow()
    {
        var held = await FaultAsync(Map("done"));
        var item = Assert.Single(held.Native.Frames.Values, frame => frame.Intervention is not null);

        var refused = await held.DeliverAsync(Open(Map("changed")), SelectiveItemRetryTests.Retry(item, "repair"));

        AssertRecorded(refused, "recovery:repair:MaterialUnavailable:");
        Assert.Null(refused.Native.Retries);
        Assert.Equal(item.Id, Assert.Single(refused.Native.Frames.Values, frame => frame.Intervention is not null).Id);
    }

    [Fact]
    public async Task An_accepted_retry_that_meets_a_changed_workflow_ends_the_run()
    {
        var workflow = Map("done");
        var held = await FaultAsync(workflow);
        var item = Assert.Single(held.Native.Frames.Values, frame => frame.Intervention is not null);
        var admitted = await held.DeliverAsync(Open(workflow), SelectiveItemRetryTests.Retry(item, "repair"));

        var ended = await admitted.ResumeAsync(Open(Map("changed")));

        Assert.Equal(Contract.ActorStatus.Faulted, ended.Status);
        Assert.Equal(Burst.MaterialChangedFaultCode, ended.SubStatus);
    }

    private async Task<NativeTurn> FaultAsync(Workflow workflow)
    {
        var waiting = await NativeTurn.StartAsync(Open(workflow), workflow);
        Assert.Single(waiting.Native.Waits);
        return await waiting.DeliverAsync(Open(workflow), Ready("first"));
    }

    private Workflow Map(string text) => NativeExecutableMapper.Map(
        Executable(Sequence("root",
            SelectiveItemRetryTests.Retryable(Node("item", Types.Event, [Literal("EventName", "acme.ready", "String")])),
            WriteLine("after", Literal("text", text)))),
        KernelHostCapabilities.All, null, activityRegistry: _services.GetRequiredService<Activities.IActivityRegistry>());

    private NativeExecutionModel Open(Workflow workflow)
    {
        var installed = new RegisteredLeafInvocation();
        return new(new WorkflowRegistry().Add(workflow), new NativeExecutionOptions
        {
            HostedComposites = new InstalledComposites(_services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, token) => call.WaitCallback is { State: not null } && !_repaired
                ? throw new TimeoutException("The warehouse did not answer.")
                : installed.RunInScopeAsync(InstalledServices().CreateAsyncScope(), call, token, appliesConnections: false)
        });
    }

    private static Contract.Message Ready(string id) =>
        new(id, NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("acme.ready", null)));

    private static void AssertRecorded(NativeTurn turn, string entry) =>
        Assert.Contains(turn.Recorded, record => record.ValueKind == JsonValueKind.String && record.GetString() == entry);
}
