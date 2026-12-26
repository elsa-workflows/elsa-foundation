using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Activities.Primitives;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;
using Activities = Elsa.Activities;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// Spec 1259: Event correlation, the match deadline and local events on the kernel host. A publication reaches a wait the
/// way the kernel routes it: by exact key, to the subscriptions the waiting instance's saved state restores, so every
/// delivery here also crosses a restart.
/// </summary>
public sealed class NativeEventInputsTests : IDisposable
{
    [Fact]
    public async Task A_correlated_wait_resumes_on_a_publish_with_its_correlation_id()
    {
        var (model, waiting) = await WaitAsync(Wait(correlationId: "order-1"));

        var resumed = await RouteAsync(model, waiting, await PublishAsync(correlationId: "order-1", payload: "paid-1"));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal("paid-1", resumed.Native.Results["wait"]!["payload"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_correlated_wait_ignores_a_publish_with_another_correlation_id()
    {
        var (model, waiting) = await WaitAsync(Wait(correlationId: "order-1"));

        var publisher = await PublishAsync(correlationId: "order-2");

        Assert.Empty(Deliveries(model, waiting, publisher));
    }

    [Fact]
    public async Task A_correlated_wait_resumes_on_a_publish_without_a_correlation_id()
    {
        var (model, waiting) = await WaitAsync(Wait(correlationId: "order-1"));

        var resumed = await RouteAsync(model, waiting, await PublishAsync(correlationId: null));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
    }

    [Fact]
    public async Task A_wait_without_a_correlation_id_ignores_a_correlated_publish_and_hears_an_uncorrelated_one()
    {
        var (model, waiting) = await WaitAsync(Wait(correlationId: "  "));

        Assert.Empty(Deliveries(model, waiting, await PublishAsync(correlationId: "order-1")));
        var resumed = await RouteAsync(model, waiting, await PublishAsync(correlationId: null));
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
    }

    [Fact]
    public async Task A_publish_uses_the_name_key_without_a_correlation_id_and_the_correlation_key_with_one()
    {
        var uncorrelated = await PublishAsync(correlationId: null);
        var correlated = await PublishAsync(correlationId: " order-1 ");

        Assert.Equal("event:paid", Assert.Single(uncorrelated.Published).Key);
        // Trimmed, and never the name key: uncorrelated waits listen there. The second key starts workflows.
        Assert.Equal((await PublishAsync(correlationId: "order-1")).Published.Select(publication => publication.Key),
            correlated.Published.Select(publication => publication.Key));
        Assert.Equal(["event-correlation", "event-start"], correlated.Published.Select(publication => publication.Key.Split(':')[0]));
    }

    [Fact]
    public async Task A_correlated_wait_subscribes_both_keys_and_removes_both_when_it_resumes()
    {
        var (model, waiting) = await WaitAsync(Wait(correlationId: "order-1"));
        string[] keys = ["event:paid", (await PublishAsync(correlationId: "order-1")).Published[0].Key];

        Assert.Equal(keys, waiting.Subscribed.Select(subscription => subscription.Key));
        Assert.Equal(waiting.Subscribed.Order(), model.RestoreWaits(waiting.Instance, waiting.Native).Subscriptions
            .Select(subscription => (subscription.Key, subscription.Wait)).Order());

        var resumed = await waiting.DeliverAsync(model, Delivery(keys[0], waiting.Subscribed[0].Wait, "null"));
        Assert.Equal(waiting.Subscribed.Order(), resumed.Unsubscribed.Order());
    }

    [Fact]
    public async Task A_wait_resumes_on_an_event_before_its_match_deadline()
    {
        var (model, waiting) = await WaitAsync(Wait(expiresAt: Deadline));
        var wait = Assert.Single(waiting.Native.Waits).Key;

        var resumed = await waiting.DeliverAtAsync(model, Deadline.ToUnixTimeMilliseconds() - 1, Delivery("event:paid", wait, "null"));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
    }

    [Fact]
    public async Task A_wait_keeps_waiting_when_an_event_arrives_at_or_after_its_match_deadline()
    {
        var (model, waiting) = await WaitAsync(Wait(expiresAt: Deadline));
        var wait = Assert.Single(waiting.Native.Waits).Key;
        Assert.Equal(Deadline.ToUnixTimeMilliseconds(), waiting.Native.Waits[wait].Expires);

        // The deadline is in the saved state, so it holds on the next host too.
        var late = await waiting.DeliverAtAsync(model, Deadline.ToUnixTimeMilliseconds(), Delivery("event:paid", wait, "null"));
        var later = await late.DeliverAtAsync(model, Deadline.ToUnixTimeMilliseconds() + 60_000,
            new Contract.Message("resume", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("paid"))));

        // Expiry neither wakes, faults nor cancels the activity: it is still waiting.
        Assert.Equal(Contract.ActorStatus.Running, later.Status);
        Assert.Equal(wait, Assert.Single(later.Native.Waits).Key);
        Assert.Empty(later.Native.Agenda);
    }

    [Fact]
    public async Task A_test_run_does_not_offer_a_wait_past_its_match_deadline()
    {
        var (_, waiting) = await WaitAsync(Wait(expiresAt: Deadline));
        var deadline = Deadline.ToUnixTimeMilliseconds();

        Assert.Single(NativeTestRunWaitControl.ReadActive(waiting.Native, deadline - 1));
        Assert.Empty(NativeTestRunWaitControl.ReadActive(waiting.Native, deadline));
    }

    [Fact]
    public async Task A_local_publish_resumes_the_wait_of_its_own_instance_without_a_kernel_publish()
    {
        var (model, first) = await StartAsync(RegisteredParallelTests.Fork(null, Wait(), Publish(local: true)));

        Assert.Empty(first.Published);
        var local = Assert.Single(first.Sent);
        Assert.Equal(first.Instance.Ref, local.Target);
        Assert.Equal(NativeKinds.LocalKey, local.Message.Kind);

        var resumed = await first.ResumeAsync(model);
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Empty(resumed.Published);
    }

    [Fact]
    public async Task A_local_publish_with_a_correlation_id_resumes_only_the_waits_that_hold_it()
    {
        var (model, first) = await StartAsync(RegisteredParallelTests.Fork(null,
            Wait("a", correlationId: "order-1"), Wait("b", correlationId: "order-1"), Wait("other", correlationId: "order-2"), Wait("plain"),
            Publish(correlationId: "order-1", local: true)));

        var resumed = await first.ResumeAsync(model);

        Assert.True(resumed.Native.Results.ContainsKey("a"));
        Assert.True(resumed.Native.Results.ContainsKey("b"));
        Assert.Equal(["other", "plain"], resumed.Native.Waits.Values.Select(wait => resumed.Native.Frames[wait.Frame].Node).Distinct().Order());
    }

    [Fact]
    public async Task A_name_only_resume_selects_one_current_wait_after_cold_restore()
    {
        var deadline = DateTimeOffset.FromUnixTimeMilliseconds(NativeTurn.DefaultNow);
        var (model, waiting) = await StartAsync(RegisteredParallelTests.Fork(null,
            Wait("expired", expiresAt: deadline), Wait("first"), Wait("second")));

        var input = new Contract.Message("resume", NativeKinds.Resume, JsonSerializer.Serialize(new ResumeStimulus("paid")));
        var resumed = await waiting.DeliverAsync(model, input);

        Assert.Equal(Contract.ActorStatus.Running, resumed.Status);
        Assert.True(resumed.Native.Results.ContainsKey("first"));
        Assert.Equal(["expired", "second"], resumed.Native.Waits.Values.Select(wait => resumed.Native.Frames[wait.Frame].Node).Order());
        Assert.Empty(resumed.Published);
    }

    [Fact]
    public async Task A_local_publish_does_not_resume_a_wait_past_its_match_deadline()
    {
        var (model, first) = await StartAsync(RegisteredParallelTests.Fork(null,
            Wait("late", expiresAt: DateTimeOffset.FromUnixTimeMilliseconds(NativeTurn.DefaultNow)), Wait("open"), Publish(local: true)));

        var resumed = await first.ResumeAsync(model);

        Assert.Equal("late", resumed.Native.Frames[Assert.Single(resumed.Native.Waits).Value.Frame].Node);
    }

    [Fact]
    public async Task A_cancelled_correlated_wait_removes_both_subscriptions()
    {
        // The first branch to finish ends the Parallel and cancels the other: here the wait for "other" wins.
        var (model, waiting) = await StartAsync(RegisteredParallelTests.Fork(1, Wait("paid", correlationId: "order-1"), Wait("other", name: "other")));
        var paid = waiting.Subscribed.Where(subscription => subscription.Key != "event:other").ToArray();
        Assert.Equal(2, paid.Length);

        var finished = await waiting.DeliverAsync(model, Delivery("event:other", waiting.Subscribed.Except(paid).Single().Wait, "null"));

        Assert.Equal(Contract.ActorStatus.Finished, finished.Status);
        Assert.Empty(paid.Except(finished.Unsubscribed));
    }

    [Fact]
    public async Task A_local_publish_without_a_correlation_id_resumes_a_correlated_wait()
    {
        var (model, first) = await StartAsync(RegisteredParallelTests.Fork(null, Wait(correlationId: "order-1"), Publish(local: true)));

        var resumed = await first.ResumeAsync(model);

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
    }

    [Fact]
    public async Task A_match_deadline_is_rounded_up_to_the_whole_millisecond_of_the_turn_clock()
    {
        var deadline = DateTimeOffset.FromUnixTimeMilliseconds(NativeTurn.DefaultNow).AddTicks(5_000);
        var (model, waiting) = await WaitAsync(Wait(expiresAt: deadline));
        var wait = Assert.Single(waiting.Native.Waits).Key;

        // At the turn clock's NativeTurn.DefaultNow the exact deadline, half a millisecond later, has not passed.
        var resumed = await waiting.DeliverAsync(model, Delivery("event:paid", wait, "null"));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
    }

    private static readonly DateTimeOffset Deadline = DateTimeOffset.FromUnixTimeMilliseconds(NativeTurn.DefaultNow + 3_600_000);

    private static ExecutableNode Wait(string id = "wait", string? correlationId = null, DateTimeOffset? expiresAt = null, string name = "paid") =>
        Node(id, Types.Event,
        [
            Literal("EventName", name, "String"), Literal("CanStartWorkflow", false, "Boolean"),
            Literal("CorrelationId", correlationId, "String"), Literal("ExpiresAt", expiresAt, "DateTimeOffset"),
        ]);

    private static ExecutableNode Publish(string? correlationId = null, bool local = false, string payload = "paid") =>
        Node("publish", Types.PublishEvent,
        [
            Literal("EventName", "paid", "String"), Literal("Payload", payload), Literal("CorrelationId", correlationId, "String"),
            Literal("IsLocalEvent", local, "Boolean"),
        ]);

    private readonly ServiceProvider _services = RegisteredParallelTests.Host.BuildServices(services =>
    {
        services.AddLogging();
        services.AddSingleton(new RuntimeTriggerCapabilities(storedPublishStarts: true));
        new ActivitiesPrimitivesFeature().ConfigureServices(services);
    });

    public void Dispose() => _services.Dispose();

    private async Task<(NativeExecutionModel Model, NativeTurn Turn)> StartAsync(ExecutableNode root)
    {
        var workflow = NativeExecutableMapper.Map(Executable(root), KernelHostCapabilities.All, null,
            activityRegistry: _services.GetRequiredService<Activities.IActivityRegistry>());
        var invocation = new RegisteredLeafInvocation();
        var model = new NativeExecutionModel(new WorkflowRegistry().Add(workflow), new NativeExecutionOptions
        {
            HostedComposites = new InstalledComposites(_services.GetRequiredService<IServiceScopeFactory>()),
            RunRegisteredLeaf = (call, token) => invocation.RunInScopeAsync(_services.CreateAsyncScope(), call, token, appliesConnections: false)
        });
        return (model, await NativeTurn.StartAsync(model, workflow));
    }

    private async Task<(NativeExecutionModel Model, NativeTurn Waiting)> WaitAsync(ExecutableNode wait)
    {
        var (model, waiting) = await StartAsync(Sequence("root", wait));
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        return (model, waiting);
    }

    private async Task<NativeTurn> PublishAsync(string? correlationId, string payload = "paid") =>
        (await StartAsync(Sequence("root", Publish(correlationId, payload: payload)))).Turn;

    // The kernel delivers a publication to every subscription of its exact key.
    private static Contract.Message[] Deliveries(NativeExecutionModel model, NativeTurn waiting, NativeTurn publisher) =>
        [.. from publication in publisher.Published
            from subscription in model.RestoreWaits(waiting.Instance, waiting.Native).Subscriptions
            where subscription.Key == publication.Key
            select Delivery(subscription.Key, subscription.Wait, publication.Payload)];

    private static Task<NativeTurn> RouteAsync(NativeExecutionModel model, NativeTurn waiting, NativeTurn publisher)
    {
        var deliveries = Deliveries(model, waiting, publisher);
        Assert.NotEmpty(deliveries);
        return waiting.DeliverAsync(model, deliveries);
    }

    private static Contract.Message Delivery(string key, string wait, string? payload) =>
        new($"delivery-{key}", Contract.Kinds.Event, payload, null, new Contract.EventDelivered(key, "event-1", wait));
}
