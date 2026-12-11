using System.Text.Json;
using Kernel.Native;
using Xunit;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Spec 1259: Event correlation, the match deadline and local events on the kernel host. A publication reaches a wait the
/// way the kernel routes it: by exact key, to the subscriptions the waiting instance's saved state restores, so every
/// delivery here also crosses a restart.
/// </summary>
public sealed class NativeEventInputsTests
{
    [Fact]
    public async Task A_correlated_wait_resumes_on_a_publish_with_its_correlation_id()
    {
        var (model, waiting) = await WaitAsync(Wait(correlationId: "order-1"));

        var resumed = await RouteAsync(model, waiting, await PublishAsync(correlationId: "order-1", payload: "paid-1"));

        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Equal("paid-1", resumed.Native.Results["wait"]!["Payload"]!.GetValue<string>());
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
        // Trimmed, and never the name key: Event starts listen there, so a correlated publish starts no run.
        Assert.Equal(EventCorrelation.Key("paid", "order-1"), Assert.Single(correlated.Published).Key);
        Assert.False(correlated.Published.Single().Key.StartsWith("event:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_correlated_wait_subscribes_both_keys_and_removes_both_when_it_resumes()
    {
        var (model, waiting) = await WaitAsync(Wait(correlationId: "order-1"));
        var wait = Assert.Single(waiting.Native.Waits).Key;
        string[] keys = ["event:paid", EventCorrelation.Key("paid", "order-1")];

        Assert.Equal(keys.Select(key => (key, wait)), waiting.Subscribed);
        Assert.Equal(keys, model.RestoreWaits(waiting.Instance, waiting.Native).Subscriptions.Select(subscription => subscription.Key));

        var resumed = await waiting.DeliverAsync(model, Delivery(keys[0], wait, "null"));
        Assert.Equal(keys.Select(key => (key, wait)), resumed.Unsubscribed);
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
    public async Task A_local_publish_resumes_the_wait_of_its_own_instance_without_a_kernel_publish()
    {
        var workflow = Wf.Workflow("workflow", Wf.Parallel("root", null, Wait(), Publish(local: true)));
        var model = Model(workflow);
        var first = await NativeTurn.StartAsync(model, workflow);

        Assert.Empty(first.Published);
        var local = Assert.Single(first.Sent);
        Assert.Equal(first.Instance.Ref, local.Target);
        Assert.Equal(NativeKinds.LocalEvent, local.Message.Kind);

        var resumed = await first.ResumeAsync(model);
        Assert.Equal(Contract.ActorStatus.Finished, resumed.Status);
        Assert.Empty(resumed.Published);
    }

    [Fact]
    public async Task A_local_publish_with_a_correlation_id_resumes_only_the_waits_that_hold_it()
    {
        var workflow = Wf.Workflow("workflow", Wf.Parallel("root", null,
            Wait("a", correlationId: "order-1"), Wait("b", correlationId: "order-1"), Wait("other", correlationId: "order-2"), Wait("plain"),
            Publish(correlationId: "order-1", local: true)));
        var model = Model(workflow);
        var first = await NativeTurn.StartAsync(model, workflow);

        var resumed = await first.ResumeAsync(model);

        Assert.True(resumed.Native.Results.ContainsKey("a"));
        Assert.True(resumed.Native.Results.ContainsKey("b"));
        Assert.Equal(["other", "plain"], resumed.Native.Waits.Values.Select(wait => resumed.Native.Frames[wait.Frame].Node).Order());
    }

    [Fact]
    public async Task A_local_publish_does_not_resume_a_wait_past_its_match_deadline()
    {
        var workflow = Wf.Workflow("workflow", Wf.Parallel("root", null,
            Wait("late", expiresAt: DateTimeOffset.FromUnixTimeMilliseconds(NativeTurn.DefaultNow)), Wait("open"), Publish(local: true)));
        var model = Model(workflow);
        var first = await NativeTurn.StartAsync(model, workflow);

        var resumed = await first.ResumeAsync(model);

        Assert.Equal("late", resumed.Native.Frames[Assert.Single(resumed.Native.Waits).Value.Frame].Node);
    }

    private static readonly DateTimeOffset Deadline = DateTimeOffset.FromUnixTimeMilliseconds(NativeTurn.DefaultNow + 3_600_000);

    private static Node Wait(string id = "wait", string? correlationId = null, DateTimeOffset? expiresAt = null)
    {
        var node = Wf.Node<Event>(id, ("EventName", "paid"), ("CanStartWorkflow", false));
        if (correlationId is not null) node.Inputs["CorrelationId"] = correlationId;
        if (expiresAt is { } deadline) node.Inputs["ExpiresAt"] = Binding.Literal(deadline);
        return node;
    }

    private static Node Publish(string? correlationId = null, bool local = false, string payload = "paid")
    {
        var node = Wf.Publish("publish", "paid", payload);
        if (correlationId is not null) node.Inputs["CorrelationId"] = correlationId;
        if (local) node.Inputs["IsLocalEvent"] = true;
        return node;
    }

    private static NativeExecutionModel Model(Workflow workflow) => new(new WorkflowRegistry().Add(workflow));

    private static async Task<(NativeExecutionModel Model, NativeTurn Waiting)> WaitAsync(Node wait)
    {
        var workflow = Wf.Workflow("waiter", Wf.Sequence("root", wait));
        var model = Model(workflow);
        var waiting = await NativeTurn.StartAsync(model, workflow);
        Assert.Equal(Contract.ActorStatus.Running, waiting.Status);
        return (model, waiting);
    }

    private static Task<NativeTurn> PublishAsync(string? correlationId, string payload = "paid") =>
        NativeTurn.StartAsync(Wf.Workflow("publisher", Wf.Sequence("root", Publish(correlationId, payload: payload))));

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
