using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Testing;
using static Elsa.Workflows.Engine.Persistence.Conformance.Context;
using ActorStart = Elsa.Actors.Core.StartSpec;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

internal static partial class DeliveryChecks
{
    private const string Slot = "orders";

    private static EventStartAdmission StartsOf(TestHost host, string tenant = Tenant) => new(host.Store, ContractScopes.Bind(tenant), pressure: null);

    private static EventStartRegistration Registration(string node = "begin", string key = Paid) =>
        new(node, key, "activation", "reference", "artifact", "selection", new ActorStart(HostSide.Workflow, "d"));

    private static Task<EventRegistrationResult> RegisterAsync(TestHost host, long revision, params EventStartRegistration[] registrations) =>
        StartsOf(host).ApplyAsync(Slot, revision, registrations, default);

    private static Task<Admission> StartAsync(TestHost host, EventStartTarget target, string? exclusiveKey = null) =>
        StartsOf(host).AdmitAsync(target.Id, selected => selected.Registration.Template with { Input = selected.Payload, ExclusiveKey = exclusiveKey },
            (_, _) => new(true), default);

    /// <summary>Publishes an event, and returns the starts that are pending once it is delivered.</summary>
    private static async Task<IReadOnlyList<EventStartTarget>> AskForStartsAsync(TestHost host, string id)
    {
        await PublishAsync(host, id);
        await DeliveredAsync(host, id);
        return await StartsOf(host).ListPendingAsync();
    }

    private static async Task EventStarts(TestHost host)
    {
        var (begin, elsewhere) = (Registration(), Registration("elsewhere", "event:shipped"));
        Equal(EventRegistrationResult.Applied, await RegisterAsync(host, 1, begin, elsewhere), "the registration");
        Equal(EventRegistrationResult.Applied, await StartsOf(host, "other").ApplyAsync(Slot, 1, [begin], default), "another tenant's registration");

        var target = (await AskForStartsAsync(host, "1")).Single();
        Equal(new(Tenant, target.Id, Slot, 1, "1", Paid, "content of 1", begin), target, "the start that the event asked for");
        Equal(0, (await StartsOf(host, "other").ListPendingAsync()).Count, "starts of another tenant");

        var started = await StartAsync(host, target);
        Equal(AdmissionOutcome.Accepted, started.Outcome, "the start");
        Equal(new(AdmissionOutcome.Duplicate, started.Actor), await StartAsync(host, target), "its repeat");
        Equal(0, (await StartsOf(host).ListPendingAsync()).Count, "starts that are still pending");
        await host.RunUntilAsync(() => host.ReceivedBy(started).Count == 1);
        Equal("content of 1", host.ReceivedBy(started).Single().Payload, "what the workflow started with");

        Equal(0, await StartsOf(host).PruneSettledAsync(default), "starts that are forgotten right away");
        var later = DateTimeOffset.UtcNow.Add(EventStartRules.ReplayWindow).AddMinutes(1).ToUnixTimeMilliseconds();
        Equal(0, await ForgetAsync("other"), "starts that are forgotten for another tenant");
        Equal(1, await ForgetAsync(Tenant), "starts that are forgotten once a repeat is no longer answered");
        Equal(RefusalReason.TargetMismatch, (await StartAsync(host, target)).Reason, "a repeat after that");

        Task<int> ForgetAsync(string tenant) =>
            host.Store.RunAsync((transaction, token) => transaction.ForgetSettledEventStartsAsync(tenant, later, 10, token), default);
    }

    private static async Task ConcurrentEventStart(TestHost host)
    {
        await RegisterAsync(host, 1, Registration());
        var target = (await AskForStartsAsync(host, "1")).Single();
        var started = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => StartAsync(host, target)));
        Equal(1, started.Count(start => start.Outcome == AdmissionOutcome.Accepted), "accepted starts");
        Equal(1, started.Select(start => start.Actor).Distinct().Count(), "workflows that the starts name");
    }

    private static async Task RefusedEventStart(TestHost host)
    {
        await RegisterAsync(host, 1, Registration());
        var target = (await AskForStartsAsync(host, "1")).Single();
        var changed = await StartsOf(host).AdmitAsync(target.Id, _ => new(HostSide.Workflow, "another definition"), (_, _) => new(true), default);
        Equal(RefusalReason.TargetMismatch, changed.Reason, "a start of something else than what was registered");
        var unprotected = await StartsOf(host).AdmitAsync(target.Id, selected => selected.Registration.Template, (_, _) => new(false), default);
        Equal(RefusalReason.TargetMismatch, unprotected.Reason, "a start that its host does not protect");
        Equal(target, (await StartsOf(host).ListPendingAsync()).Single(), "what is still pending");

        await host.StartAsync("active", exclusiveKey: "daily");
        Equal(RefusalReason.AlreadyRunning, (await StartAsync(host, target, exclusiveKey: "daily")).Reason, "a start whose key another workflow holds");
        Equal(0, (await StartsOf(host).ListPendingAsync()).Count, "starts that wait for the end of that workflow");
    }

    private static async Task ReplacedRegistration(TestHost host)
    {
        await StartsOf(host).ApplyAsync("another slot", 1, [Registration()], default);
        await RegisterAsync(host, 1, Registration());
        Equal(false, await StartsOf(host).ConfirmDrainedAsync(Slot, 1, default), "whether the current revision is done");
        await PublishAsync(host, "1");
        await RegisterAsync(host, 2, Registration("shipped", "event:shipped"));
        Equal(false, await StartsOf(host).ConfirmDrainedAsync(Slot, 1, default), "whether the old revision is done while its event is being delivered");
        await DeliveredAsync(host, "1");
        var target = (await StartsOf(host).ListPendingAsync()).Single(start => start.Slot == Slot);
        Equal((1L, Registration()), (target.Revision, target.Registration), "what the event starts");
        Equal(false, await StartsOf(host).ConfirmDrainedAsync(Slot, 1, default), "whether the old revision is done while its start is pending");
        Equal(AdmissionOutcome.Accepted, (await StartAsync(host, target)).Outcome, "the start");
        Equal(true, await StartsOf(host).ConfirmDrainedAsync(Slot, 1, default), "whether the old revision is done after its last start, although another slot has one");
        Equal(0, (await AskForStartsAsync(host, "2")).Count(start => start.Slot == Slot), "starts by an event after the change");
    }

    private static async Task RegistrationOrder(TestHost host)
    {
        Equal(EventRegistrationResult.Applied, await RegisterAsync(host, 5, Registration()), "the first revision");
        Equal(EventRegistrationResult.Duplicate, await RegisterAsync(host, 5, Registration()), "its repeat");
        Equal(EventRegistrationResult.Conflict, await RegisterAsync(host, 5), "the same revision with other keys");
        Equal(EventRegistrationResult.Stale, await RegisterAsync(host, 4), "an older revision");

        var results = await Task.WhenAll(Enumerable.Range(6, 8).Select(revision => RegisterAsync(host, revision, Registration("node-" + revision))));
        That(results.All(result => result is EventRegistrationResult.Applied or EventRegistrationResult.Stale), "a newer revision was neither applied nor stale");
        Equal("node-13", (await AskForStartsAsync(host, "1")).Single().Registration.Node, "the node that the newest revision starts");
    }

    private static async Task NoChangeWhilePublishing(TestHost host)
    {
        await WaitsAsync(host, () => RegisterAsync(host, 1, Registration()), HoldKeyAsync);
        await WaitsAsync(host, () => RegisterAsync(host, 2), HoldKeyAsync);
        await WaitsAsync(host, () => RegisterAsync(host, 3), (transaction, token) => transaction.LockEventSlotAsync(Tenant, Slot, token));

        static Task HoldKeyAsync(IDeliveryTransaction transaction, CancellationToken token) => transaction.LockEventKeysAsync([PaidKey], token);
    }

    private static async Task PagesOfEventStarts(TestHost host)
    {
        await RegisterAsync(host, 1, Registration());
        var starts = StartsOf(host);
        Equal(0, await starts.ReadPendingTailAsync(default), "the last start before there is one");
        foreach (var id in new[] { "1", "2", "3" }) await AskForStartsAsync(host, id);
        var tail = await starts.ReadPendingTailAsync(default);
        await AskForStartsAsync(host, "4");

        var first = await starts.ReadPendingPageAsync(0, tail, 2, default);
        var second = await starts.ReadPendingPageAsync(first[^1].Ordinal, tail, 2, default);
        Equal("1, 2", string.Join(", ", first.Select(item => item.Target.EventId)), "the first page");
        Equal("3", string.Join(", ", second.Select(item => item.Target.EventId)), "the second page, up to where the scan began");
        That(await starts.ReadPendingTailAsync(default) > tail, "a later start did not come after the earlier ones");
    }

    private static async Task Outbox(TestHost host)
    {
        var outbox = new EventOutbox(host.Store, ContractScopes.Bind(Tenant));
        var (publisher, foreign) = (await host.StartAsync("order"), await host.StartAsync("order", tenant: "other"));
        await PublishFromAsync(foreign, "foreign", "other");
        foreach (var content in new[] { "first", "second" }) await PublishFromAsync(publisher, content, Tenant);

        var pending = await outbox.ReadAsync();
        Equal("first, second", string.Join(", ", pending.Select(outgoing => outgoing.Payload)), "what the host hands on");
        That(pending.All(outgoing => outgoing.Publisher == publisher.Actor && outgoing.EventName == Paid), "an event names another publisher or key");
        Equal("second", (await outbox.ReadAsync(pending[0].Cursor)).Single().Payload, "what comes after the first event");

        Equal(false, await outbox.AcknowledgeAsync(pending[0].Occurrence, pending[1].TransferFingerprint), "whether the receipt of another event counts");
        Equal(true, await outbox.AcknowledgeAsync(pending[0].Occurrence, pending[0].TransferFingerprint), "whether the first event is done");
        Equal(false, await outbox.AcknowledgeAsync(pending[0].Occurrence, pending[0].TransferFingerprint), "whether it is done again");
        Equal("second", (await outbox.ReadAsync()).Single().Payload, "what is left");

        var refused = false;
        try { await new EventOutbox(host.Store, ContractScopes.Bind("other")).ReadAsync(); }
        catch (NotSupportedException) { refused = true; }
        That(refused, "a tenant whose events are not handed on could read them");

        async Task PublishFromAsync(Admission workflow, string content, string tenant)
        {
            await host.SendAsync(workflow, content, TestWorkflow.Publish, tenant);
            await host.RunUntilAsync(() => host.ReceivedBy(workflow).Any(message => message.Payload == content));
        }
    }
}
