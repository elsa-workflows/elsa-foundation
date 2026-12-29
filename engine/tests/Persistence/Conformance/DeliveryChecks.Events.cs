using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using static Elsa.Workflows.Engine.Persistence.Conformance.Context;
using HeldRootAdmission = Elsa.Workflows.Engine.Durable.HeldRootAdmission;
using HeldRootRequest = Elsa.Workflows.Engine.Durable.HeldRootRequest;
using Kinds = Elsa.Workflows.Engine.Durable.Kinds;
using Requests = Elsa.Workflows.Engine.Durable.Requests;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

internal static partial class DeliveryChecks
{
    private const string Paid = TestWorkflow.Paid, PaidKey = Tenant + "_" + Paid;
    private static readonly AddOptions KeepForAnHour = new() { KeepFor = TimeSpan.FromHours(1) };

    private static EventAdmission EventsOf(TestHost host, TimeSpan? window = null) => new(host.Store, window ?? Window, pressure: null);

    private static Task<Admission> PublishAsync(TestHost host, string id, AddOptions? options = null, TimeSpan? window = null, string key = Paid) =>
        EventsOf(host, window).PublishAsync(Tenant, key, id, "content of " + id, options, default);

    private static string EventsFor(TestHost host, Admission workflow) =>
        string.Join(", ", host.ReceivedBy(workflow).Where(message => message.Kind == Kinds.Event).Select(message => message.Payload));

    /// <summary>Lets every wait look at the events that were there before it, and returns what the workflow has then.</summary>
    private static async Task<string> CatchUpAsync(TestHost host, Admission workflow)
    {
        while (await new KeptEvents(host.Store).CatchUpAsync(default)) { }
        await host.SendAsync(workflow, "after " + Guid.NewGuid());
        var before = host.ReceivedBy(workflow).Count(message => message.Kind == "note");
        await host.RunUntilAsync(() => host.ReceivedBy(workflow).Count(message => message.Kind == "note") > before);
        return EventsFor(host, workflow);
    }

    private static Task DeliveredAsync(TestHost host, string id) =>
        host.RunUntilAsync(async () => (await ReceiptAsync(host, id))!.Status == PublicationStatus.Matched);

    private static Task<EventReceipt?> ReceiptAsync(TestHost host, string id) =>
        host.Store.RunAsync((transaction, token) => transaction.FindEventReceiptAsync(Tenant, PaidKey, id, token), default, readOnly: true);

    private static async Task Events(TestHost host)
    {
        var (first, second) = (await host.WaitForAsync(Paid, "first"), await host.WaitForAsync(Paid, "second"));
        var (elsewhere, foreign) = (await host.WaitForAsync("event:shipped", "elsewhere"), await host.WaitForAsync(Paid, "foreign", tenant: "other"));

        var published = await PublishAsync(host, "1");
        Equal(new(AdmissionOutcome.Accepted) { Publication = new(Paid, "1", published.Publication!.Incarnation, PublicationStatus.Pending) }, published, "the event");
        Equal(published with { Outcome = AdmissionOutcome.Duplicate }, await PublishAsync(host, "1"), "its repeat");
        await host.RunUntilAsync(() => EventsFor(host, first) != "" && EventsFor(host, second) != "");
        Equal(published.Publication with { Status = PublicationStatus.Matched }, (await PublishAsync(host, "1")).Publication, "a repeat after the delivery");
        await host.RunAsync();
        Equal("content of 1", EventsFor(host, first), "what the first workflow got");
        Equal("content of 1", EventsFor(host, second), "what the second workflow got");
        Equal("", EventsFor(host, elsewhere), "what a workflow got that waits for something else");
        Equal("", EventsFor(host, foreign), "what a workflow of another tenant got");
        Equal(RefusalReason.InvalidEventId, (await PublishAsync(host, "~1")).Reason, "an id that is kept for the events of workflows");
    }

    private static async Task ConcurrentEvents(TestHost host)
    {
        var published = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PublishAsync(host, "1")));
        Equal(1, published.Count(admission => admission.Outcome == AdmissionOutcome.Accepted), "accepted events");
        Equal(1, published.Select(admission => admission.Publication!.Incarnation).Distinct().Count(), "events that the publishers name");
    }

    private static async Task ReusedEventId(TestHost host)
    {
        var waiting = await host.WaitForAsync(Paid, "order");
        var first = await PublishAsync(host, "1", KeepForAnHour, TimeSpan.Zero);
        await Task.Delay(20);
        Equal(AdmissionOutcome.Duplicate, (await PublishAsync(host, "1", window: TimeSpan.Zero)).Outcome, "a repeat of an event that is still being delivered");
        await DeliveredAsync(host, "1");
        var second = await PublishAsync(host, "1", window: Window);
        That(second.Outcome == AdmissionOutcome.Accepted && second.Publication!.Incarnation != first.Publication!.Incarnation, "an ended receipt still answered");
        Equal(second.Publication!.Incarnation, (await ReceiptAsync(host, "1"))!.Incarnation, "the event that the id names now");
        await host.RunUntilAsync(() => EventsFor(host, waiting) == "content of 1, content of 1");

        var late = await host.WaitForAsync(Paid, "late");
        Equal("content of 1", await CatchUpAsync(host, late), "what the first event, which is still kept, brings to a later wait");
    }

    private static async Task NoEndMeanwhile(TestHost host)
    {
        var waiting = await host.WaitForAsync(Paid, "order");
        await WaitsAsync(host, () => EndAsync(host, waiting), async (transaction, token) =>
            Equal(waiting.Actor!.Value.Id, (await transaction.HoldEventWaitsAsync(Tenant, PaidKey, "1", 10, token)).Single().Reference, "the workflow that waits"));
    }

    private static async Task NoWaitMeanwhile(TestHost host)
    {
        var starting = await host.StartAsync("order");
        await host.RunUntilAsync(() => host.ReceivedBy(starting).Count == 1);
        await WaitsAsync(host, async () =>
        {
            await host.SendAsync(starting, Paid, TestWorkflow.Wait);
            await host.RunUntilAsync(async () => (await host.Store.RunAsync((transaction, token) =>
                transaction.HoldEventWaitsAsync(Tenant, PaidKey, "1", 10, token), default)).Count == 1);
        }, (transaction, token) => transaction.LockEventKeysAsync([PaidKey], token));
    }

    private static async Task NoEndWhileCatchingUp(TestHost host)
    {
        await PublishAsync(host, "1", KeepForAnHour);
        await DeliveredAsync(host, "1");
        var waiting = await host.WaitForAsync(Paid, "order");
        await WaitsAsync(host, () => EndAsync(host, waiting), async (transaction, token) =>
        {
            var behind = (await transaction.FindWaitBehindAsync(token))!;
            await transaction.LockEventKeysAsync([behind.Key], token);
            Equal(waiting.Actor!.Value.Id, (await transaction.HoldWaitBehindAsync(behind, token))?.Receiver?.Reference, "the workflow that looks at the event");
        });
    }

    private static async Task EndAsync(TestHost host, Admission workflow)
    {
        await host.SendAsync(workflow, "stop", TestWorkflow.End);
        await host.RunUntilAsync(async () => (await host.ReadAsync(workflow))!.Terminal is not null);
    }

    /// <summary>Checks that <paramref name="other"/> cannot finish before a transaction ends that did <paramref name="hold"/>.</summary>
    private static async Task WaitsAsync(TestHost host, Func<Task> other, Func<IDeliveryTransaction, CancellationToken, Task> hold)
    {
        Task? started = null;
        await host.Store.RunAsync(async (transaction, token) =>
        {
            await hold(transaction, token);
            started ??= Task.Run(other, token);
            await Task.WhenAny(started, Task.Delay(500, token));
            That(!started.IsCompleted, "the other work did not wait");
            return true;
        }, default);
        await started!;
    }

    private static async Task KeptEvent(TestHost host)
    {
        foreach (var (id, options) in new[] { ("gone", null), ("1", KeepForAnHour), ("2", KeepForAnHour) }) await PublishAsync(host, id, options);
        await PublishAsync(host, "elsewhere", KeepForAnHour, key: "event:shipped");
        await DeliveredAsync(host, "2");
        await Task.Delay(20);
        Equal("content of 1, content of 2", await CatchUpAsync(host, await host.WaitForAsync(Paid, "order")), "what the workflow got");
        That(!await new KeptEvents(host.Store).CatchUpAsync(default), "the wait looks at the events again");

        await PublishAsync(host, "3", KeepForAnHour);
        var meanwhile = await host.WaitForAsync(Paid, "meanwhile"); // The same runs deliver the event, so it can reach the workflow both ways.
        Equal(1, (await CatchUpAsync(host, meanwhile)).Split(", ").Count(content => content == "content of 3"), "times that the workflow got the event");

        var ended = await host.WaitForAsync(Paid, "ended");
        await host.SendAsync(ended, "stop", TestWorkflow.End);
        await host.RunUntilAsync(async () => (await host.ReadAsync(ended))!.Terminal is not null);
        while (await new KeptEvents(host.Store).CatchUpAsync(default)) { }
        Equal("", EventsFor(host, ended), "what a workflow got that ended before it looked");
    }

    private static async Task ExpiredEvents(TestHost host)
    {
        var kept = new KeptEvents(host.Store);
        await PublishAsync(host, "short");
        await PublishAsync(host, "long", KeepForAnHour);
        await Task.Delay(20);
        That(!await kept.CleanUpAsync(default), "an event went before it was delivered");
        await DeliveredAsync(host, "short");
        var waiting = await host.StartAsync("order");
        await host.RunUntilAsync(() => host.ReceivedBy(waiting).Count == 1);

        // The wait has to begin within this time.
        await PublishAsync(host, "seen", new() { KeepFor = TimeSpan.FromSeconds(5) }, TimeSpan.Zero);
        var deadline = await host.Store.RunAsync((transaction, token) => transaction.ReadClockAsync(token), default, readOnly: true) + 5_000;
        await DeliveredAsync(host, "seen");
        await host.SendAsync(waiting, Paid, TestWorkflow.Wait);
        await host.RunUntilAsync(() => host.ReceivedBy(waiting).Count == 2);
        while (await host.Store.RunAsync((transaction, token) => transaction.ReadClockAsync(token), default, readOnly: true) <= deadline) await Task.Delay(100);

        That(await kept.CleanUpAsync(default) && !await kept.CleanUpAsync(default), "the clean-up did not take one step");
        Equal(AdmissionOutcome.Duplicate, (await PublishAsync(host, "short")).Outcome, "a repeat of an event of which the receipt is left");
        Equal("content of long, content of seen", await CatchUpAsync(host, waiting), "what the wait got that began in time");
        That(await kept.CleanUpAsync(default) && !await kept.CleanUpAsync(default), "the event stayed that the wait has seen");
        That(await ReceiptAsync(host, "seen") is null, "an event without a receipt stayed");
        Equal("content of long", await CatchUpAsync(host, await host.WaitForAsync(Paid, "late")), "what the wait got that began too late");
    }

    private static async Task EventHorizon(TestHost host)
    {
        await PublishAsync(host, "1", KeepForAnHour);
        await PublishAsync(host, "2", new() { KeepFor = TimeSpan.FromHours(3) });
        await DeliveredAsync(host, "2");
        await host.Store.RunAsync(async (transaction, token) =>
        {
            var now = await transaction.ReadClockAsync(token);
            foreach (var hours in new[] { 2, 0 }) await transaction.RaiseEventHorizonAsync(Tenant, now + hours * 3_600_000, token);
            return true;
        }, default);
        Equal("content of 2", await CatchUpAsync(host, await host.WaitForAsync(Paid, "order")), "what the workflow got");
    }

    private static async Task ForgottenDeliveries(TestHost host)
    {
        foreach (var operation in new[] { "a", "b", "c" }) await host.WaitForAsync(Paid, operation);
        foreach (var id in new[] { "1", "2" }) await PublishAsync(host, id);
        await host.RunUntilAsync(() => host.Workflows.Received.Count(received => received.Message.Kind == Kinds.Event) == 6);
        var expired = await host.Store.RunAsync(async (transaction, token) =>
            await transaction.ReadExpiredEventsAsync(await transaction.ReadClockAsync(token) + 1, among: null, 10, token), default, readOnly: true);
        Equal(2, expired.Count, "events whose time is over");
        Equal(0, (await host.Store.RunAsync((transaction, token) =>
            transaction.ReadExpiredEventsAsync(expired[0].KeptUntil!.Value, among: null, 10, token), default, readOnly: true)).Count, "events that went before their time was over");
        foreach (var (step, done) in new[] { (1, false), (2, true) })
            Equal(done, await host.Store.RunAsync((transaction, token) =>
                transaction.ForgetDeliveriesAsync([.. expired.Select(row => row.Occurrence)], 4, token), default), "whether step " + step + " is the last");
    }

    private static async Task HeldEvent(TestHost host)
    {
        var requests = new Requests();
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
        Equal(HeldRootAdmission.NoWaiter, await RequestAsync(Open("1")), "an event for which nobody waits");
        var first = await host.WaitForAsync(Paid, "first");
        Equal(HeldRootAdmission.Expired, await RequestAsync(Open("1", deadline: 1)), "an event whose publisher is late");

        var single = Open("1") with { SingleWait = true };
        Equal(HeldRootAdmission.Accepted, await RequestAsync(single), "an event for the only workflow that waits");
        Equal(first.Actor, single.Receiver, "the workflow that answers");
        Equal(HeldRootAdmission.Duplicate, await RequestAsync(Open("1")), "its repeat");

        var second = await host.WaitForAsync(Paid, "second");
        Equal(HeldRootAdmission.Refused, await RequestAsync(Open("2") with { SingleWait = true }), "an event for one of two workflows that wait");
        var both = Open("2");
        Equal(HeldRootAdmission.Accepted, await RequestAsync(both), "an event for both");
        Equal(2, both.Caller.EventRecipientCount, "answers that the publisher expects");
        await host.RunUntilAsync(() => EventsFor(host, second) == "answer 2" && EventsFor(host, first) == "answer 1, answer 2");

        HeldRootRequest Open(string id, long? deadline = null) =>
            new(Tenant, "node", requests.OpenBound(id, deadline ?? tomorrow, Tenant, ambient: null), ReleaseBeforeCommit: false, KeepFor: null);
        Task<HeldRootAdmission> RequestAsync(HeldRootRequest request) => EventsOf(host).PublishAsync(request, Paid, "answer " + request.Caller.Id, default);
    }

    private static async Task PreparedWaits(TestHost host)
    {
        var (paid, shipped) = (await host.WaitForAsync(Paid, "paid"), await host.WaitForAsync("event:shipped", "shipped"));
        PreparedWaitDelivery[] deliveries = [new(Paid, "one", "ait"), new("event:shipped", "two"), new("event:nobody", "three")];

        var conflict = await Fails<PreparedWaitAuthorityConflictException>(() => DeliverAsync("a", [deliveries[0], deliveries[1] with { RequiredWaitSuffix = "other" }]));
        That(conflict, "a wait took a delivery that was not meant for it");
        That(await Fails<NotSupportedException>(() => DeliverAsync("a", deliveries, allowNew: false)), "a first delivery that was not allowed");

        var receipt = await DeliverAsync("a", deliveries);
        Equal(2, receipt.Count, "deliveries");
        Equal(receipt, await DeliverAsync("a", deliveries, allowNew: false), "the repeat");
        That(await Fails<InvalidOperationException>(() => DeliverAsync("a", [deliveries[0]])), "a repeat with other content was taken for the first");
        await host.RunUntilAsync(() => EventsFor(host, paid) == "one" && EventsFor(host, shipped) == "two");
        await host.RunAsync();
        Equal("one", EventsFor(host, paid), "what the workflow got in the end");

        Task<PreparedWaitReceipt> DeliverAsync(string operation, PreparedWaitDelivery[] all, bool allowNew = true) => EventsOf(host)
            .DeliverPreparedWaitsAsync(Scope, FoundationRootCreator.OperationDigest(operation).ToLowerInvariant(), new string('0', 64), all, allowNew, default);

        static async Task<bool> Fails<T>(Func<Task> work) where T : Exception
        {
            try { await work(); }
            catch (T) { return true; }
            return false;
        }
    }
}
