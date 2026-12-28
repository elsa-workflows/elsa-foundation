using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Core;
using static Elsa.Workflows.Engine.Persistence.Conformance.Context;
using IActorType = Elsa.Actors.Core.IActorType;
using IJob = Elsa.Actors.Core.IJob;
using Kinds = Elsa.Workflows.Engine.Durable.Kinds;
using Message = Elsa.Actors.Core.Message;
using StartSpec = Elsa.Workflows.Engine.Durable.StartSpec;

namespace Elsa.Workflows.Engine.Persistence.Conformance;

/// <summary>
/// What an <see cref="IDeliveryStore"/> must do for the rules that use it. The cases run those rules, and read back what reached the
/// workflows from the workflows themselves. The checks of the hosts (engine/tests/Model/Checks) cover events
/// that could not be delivered or that an operator skipped, an event that is sent again after its message is gone, the kept responses,
/// each kind of work that keeps an ended workflow, and what a host puts around its store: the wake of an owner, and the turns that callers
/// take on a SQLite file.
/// No case can show from outside which errors pass, or that a commit which has begun waits for the caller only.
/// </summary>
internal static partial class DeliveryChecks
{
    private const string Tenant = DeliverySide.OutboxTenant;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    private static readonly string OrderDigest = FoundationRootCreator.OperationDigest("order");

    internal static IReadOnlyList<Case> Cases { get; } =
    [
        New("a start creates one workflow, and its repeats find it", RepeatedStart),
        New("one of many starts at the same time creates the workflow", ConcurrentStarts),
        New("a start is accepted again once its receipt ended", ExpiredReceipt),
        New("a workflow holds its exclusive key until it ends", ExclusiveKey),
        New("work that fails leaves nothing behind", RolledBack),
        New("work whose time is up leaves nothing behind", LateWork),
        New("a read does not wait for the work that writes", ReadBesideWrite),
        New("a protected start is prepared, then born, and its proofs say so", ProtectedStart),
        New("a protected start that its host refuses never starts", RefusedProtection),
        New("a preparation is removed once its deadline passed", ExpiredPreparation),
        New("a message reaches its workflow once, also before the first turn", Messages),
        New("one of many equal messages at the same time is accepted", ConcurrentMessages),
        New("an ended workflow refuses a message, but answers the repeat of an earlier one", MessageAfterEnd),
        New("a command applies to what the operator selected", Commands),
        New("a workflow takes a limited number of commands whose callers wait", HeldCallers),
        New("a parked workflow retries its failed delivery", RetryFailedDelivery),
        New("a schedule takes controls in the order of their revisions", ScheduleControls),
        New("many controls at the same time create one schedule, and the newest one wins", ConcurrentControls),
        New("an occurrence of a schedule starts one workflow", Occurrences),
        New("one of many changes of a retention policy at the same time applies", ConcurrentPolicies),
        New("a retention policy that its rules did not write is refused", ForeignPolicy),
        New("a retention policy stays as it is while a sweep deletes by it", HeldPolicy),
        New("a shorter window says how many workflows it deletes", NewlyExpired),
        New("a sweep goes through the ended workflows, oldest first", Sweep),
        New("two sweeps at the same time delete each workflow once", ConcurrentSweeps),
        New("a workflow that got work after a sweep saw it is kept", WorkAfterRead),
        New("an event reaches the workflows that wait for it, once", Events),
        New("one of many equal events at the same time is accepted", ConcurrentEvents),
        New("an event id can be used again once its receipt ended", ReusedEventId),
        New("a workflow does not end while an event looks for those that wait", NoEndMeanwhile),
        New("a workflow does not begin to wait while an event is published", NoWaitMeanwhile),
        New("a kept event reaches a workflow that begins to wait later", KeptEvent),
        New("a workflow does not end while its wait looks at a kept event", NoEndWhileCatchingUp),
        New("a wait gets no event that is kept shorter than one that is gone", EventHorizon),
        New("a kept event goes once its time is over and every wait has looked at it", ExpiredEvents),
        New("an event with many deliveries is cleaned up in steps", ForgottenDeliveries),
        New("an event whose publisher waits goes at once to those that wait for it", HeldEvent),
        New("prepared waits get their deliveries all together, once", PreparedWaits),
        New("an event starts the workflows that are registered for it, once", EventStarts),
        New("one of many attempts at the same event start creates the workflow", ConcurrentEventStart),
        New("a refused event start stays, unless another workflow holds its exclusive key", RefusedEventStart),
        New("an event starts what was registered when it was accepted", ReplacedRegistration),
        New("a slot takes registrations in the order of their revisions", RegistrationOrder),
        New("a registration does not change while an event is published", NoChangeWhilePublishing),
        New("event starts are read in the order of their events", PagesOfEventStarts),
        New("the events of workflows stay in the outbox until the host confirms them", Outbox),
    ];

    private static Case New(string name, Func<Host, Task> body) => new("deliveries: " + name, Level.Required, async context =>
    {
        if (context.Provided.OpenDeliveries() is not { } opening) throw new SkipException("the store takes no deliveries");
        await using var host = new Host(await opening);
        await body(host);
    }, Partitions: 1);

    private static async Task RepeatedStart(Host host)
    {
        var started = await host.StartAsync("order");
        Equal(AdmissionOutcome.Accepted, started.Outcome, "the start");
        Equal(new(AdmissionOutcome.Duplicate, started.Actor), await host.StartAsync("order"), "its repeat");
        var other = await host.StartAsync("order", tenant: "other");
        That(other.Outcome == AdmissionOutcome.Accepted && other.Actor != started.Actor, "another tenant's operation with the same id found this tenant's workflow");

        await host.RunUntilAsync(() => host.Workflows.Received.Count == 2);
        Equal(new(AdmissionOutcome.Duplicate, started.Actor), await host.StartAsync("order"), "a repeat after the first turn");
        await host.RunAsync();
        That(host.ReceivedBy(started) is [{ Kind: Kinds.Start }], "the workflow was not started exactly once");
    }

    private static async Task ConcurrentStarts(Host host)
    {
        var started = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.StartAsync("order")));
        Equal(1, started.Count(start => start.Outcome == AdmissionOutcome.Accepted), "accepted starts");
        Equal(1, started.Select(start => start.Actor).Distinct().Count(), "workflows that the starts name");
    }

    private static async Task ExpiredReceipt(Host host)
    {
        var first = await host.StartAsync("order", keepFor: TimeSpan.FromMilliseconds(1));
        await Task.Delay(50);
        var second = await host.StartAsync("order");
        That(second.Outcome == AdmissionOutcome.Accepted && second.Actor != first.Actor, "an ended receipt still answered");
    }

    private static async Task ExclusiveKey(Host host)
    {
        var first = await host.StartAsync("first", exclusiveKey: "daily");
        Equal(RefusalReason.AlreadyRunning, (await host.StartAsync("second", exclusiveKey: "daily")).Reason, "a second workflow with the key");
        await host.SendAsync(first, "stop", Probe.End);
        await host.RunUntilAsync(() => host.ReceivedBy(first).Any(message => message.Kind == Probe.End));
        Equal(AdmissionOutcome.Accepted, (await host.StartAsync("second", exclusiveKey: "daily")).Outcome, "a second workflow after the first ended");
    }

    private static async Task RolledBack(Host host)
    {
        var stopped = false;
        try
        {
            await host.Store.RunAsync<bool>(async (transaction, token) =>
            {
                var reference = await CreateRootAsync(transaction, token);
                Equal(reference, await transaction.FindStartedAsync(Tenant, OrderDigest, token), "the workflow that the transaction itself created");
                throw new InvalidTimeZoneException();
            }, default);
        }
        catch (InvalidTimeZoneException) { stopped = true; }
        That(stopped, "the store hid the exception of the work");
        That(await host.Store.RunAsync((transaction, token) => transaction.FindStartedAsync(Tenant, OrderDigest, token), default, readOnly: true) is null, "the receipt stayed");
        await host.RunAsync();
        Equal(0, host.Workflows.Received.Count, "messages of the workflow that was rolled back");
    }

    private static async Task LateWork(Host host)
    {
        using var budget = new CancellationTokenSource();
        var stopped = false;
        try
        {
            // The caller still waits, but the work itself is late.
            await host.Store.RunAsync(async (transaction, token) =>
            {
                var reference = await CreateRootAsync(transaction, token);
                await budget.CancelAsync();
                return reference;
            }, budget.Token, caller: CancellationToken.None);
        }
        catch (OperationCanceledException) { stopped = true; }
        That(stopped, "the store reported a result of late work");
        Equal(AdmissionOutcome.Accepted, (await host.StartAsync("order")).Outcome, "the start after the late one");
    }

    private static async Task ReadBesideWrite(Host host)
    {
        await host.Store.RunAsync(async (transaction, token) =>
        {
            await CreateRootAsync(transaction, token);
            var read = Task.Run(() => host.Store.RunAsync((other, ct) => other.FindStartedAsync(Tenant, OrderDigest, ct), token, readOnly: true), token);
            That(await read.WaitAsync(TimeSpan.FromSeconds(5), token) is null, "a read saw what was not committed");
            return true;
        }, default);
    }

    private static async Task ProtectedStart(Host host)
    {
        PendingRootStart? offer = null;
        var spec = Host.Spec() with { Labels = Durable.StartLabels.Encode(new Dictionary<string, string> { [Durable.StartLabels.ExecutableLabel] = "v1" }) };
        Equal(false, await host.Proofs.HasLiveExecutableAsync("v1", default), "a live workflow before the start");

        var admission = await host.StartProtectedAsync("order", spec, async (pending, token) =>
        {
            offer = pending;
            That(!await host.Proofs.HasStartedAsync(pending.Actor, pending.Issuance, token), "a preparation counts as a birth");
            Equal(true, await host.Proofs.HasLiveExecutableAsync("v1", token), "whether the preparation keeps its executable");
            return true;
        });
        Equal(new(AdmissionOutcome.Accepted, offer!.Actor), admission!, "the protected start");
        That(await host.Proofs.HasStartedAsync(offer.Actor, offer.Issuance, default), "the birth has no proof");
        That(!await new PreparedStartProofs(host.Store, ContractScopes.Bind("other")).HasStartedAsync(offer.Actor, offer.Issuance, default), "another tenant got proof of the birth");
        Equal(RootStartProof.Unresolved, await host.Proofs.ConfirmAsync(offer.Actor, offer.Issuance, default), "the proof of a workflow that runs");
        Equal(true, await host.Proofs.HasLiveExecutableAsync("v1", default), "whether the workflow keeps its executable");

        var repeat = await host.StartProtectedAsync("order", spec, (_, _) => throw new ConformanceException("the host was asked to protect a repeat"));
        Equal(new(AdmissionOutcome.Duplicate, offer.Actor), repeat!, "the repeat");
        await host.RunUntilAsync(() => host.ReceivedBy(admission!).Count == 1);
    }

    private static async Task RefusedProtection(Host host)
    {
        PendingRootStart? offer = null;
        var refused = await Refusal(() => host.StartProtectedAsync("order", Host.Spec(), (pending, _) => { offer = pending; return new(false); }));
        Equal(RefusalReason.TargetMismatch, refused.Reason, "a start that its host does not protect");
        Equal(RootStartProof.PreparationDisarmed, await host.Proofs.ConfirmAsync(offer!.Actor, offer.Issuance, default), "the proof of the refused start");
        await host.RunAsync();
        Equal(0, host.Workflows.Received.Count, "messages of the workflow that never started");
        Equal(AdmissionOutcome.Accepted, (await host.StartProtectedAsync("order", Host.Spec(), (_, _) => new(true)))!.Outcome, "the operation once it is protected");
    }

    private static async Task ExpiredPreparation(Host host)
    {
        await host.Store.RunAsync(async (transaction, token) =>
        {
            foreach (var (name, deadline) in new[] { ("late", 1L), ("open", long.MaxValue) })
            {
                var actor = InstanceRef.In(0, name);
                await transaction.RecordPreparationAsync(new(Tenant, FoundationRootCreator.OperationDigest(name), actor.Id, actor.Partition, OrderDigest,
                    "v1:" + OrderDigest, deadline), name, token);
            }
            return true;
        }, default);
        Equal(1, await host.Proofs.PruneAsync(default), "removed preparations");
        Equal(false, await host.Proofs.HasLiveExecutableAsync("late", default), "whether the late preparation keeps its executable");
        Equal(true, await host.Proofs.HasLiveExecutableAsync("open", default), "whether the open preparation keeps its executable");
    }

    private static async Task Messages(Host host)
    {
        var started = await host.StartAsync("order");
        Equal(new(AdmissionOutcome.Accepted, started.Actor), await host.SendAsync(started, "1"), "a message before the first turn");
        Equal(new(AdmissionOutcome.Duplicate, started.Actor), await host.SendAsync(started, "1"), "its repeat");
        await host.RunUntilAsync(() => host.ReceivedBy(started).Count == 2);
        await host.SendAsync(started, "2");
        Equal(AdmissionOutcome.Duplicate, (await host.SendAsync(started, "1")).Outcome, "a repeat after the delivery");
        await host.RunUntilAsync(() => host.ReceivedBy(started).Count == 3);
        await host.RunAsync();
        Equal($"{Kinds.Start}, 1, 2", string.Join(", ", host.ReceivedBy(started).Select(message => message.Payload ?? message.Kind)), "what the workflow received");

        Equal(RefusalReason.TargetMismatch, (await host.SendAsync(started, "3", tenant: "other")).Reason, "a message of another tenant");
        Equal(RefusalReason.TargetMismatch, (await host.SendAsync(new(AdmissionOutcome.Accepted, new ActorRef(new string('A', 64))), "3")).Reason, "a message for no workflow");
    }

    private static async Task ConcurrentMessages(Host host)
    {
        var started = await host.StartAsync("order");
        var sent = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.SendAsync(started, "1")));
        Equal(1, sent.Count(message => message.Outcome == AdmissionOutcome.Accepted), "accepted messages");
        Equal(7, sent.Count(message => message.Outcome == AdmissionOutcome.Duplicate), "duplicates");
    }

    private static async Task MessageAfterEnd(Host host)
    {
        var started = await host.StartAsync("order");
        await host.SendAsync(started, "1");
        await host.SendAsync(started, "stop", Probe.End);
        await host.RunUntilAsync(async () => (await host.ReadAsync(started))?.Terminal is not null);
        Equal(AdmissionOutcome.Duplicate, (await host.SendAsync(started, "1")).Outcome, "the repeat of an earlier message");
        Equal(AdmissionOutcome.Refused, (await host.SendAsync(started, "2")).Outcome, "a new message");
    }

    private static async Task Commands(Host host)
    {
        var (started, other) = (await host.StartAsync("order"), await host.StartAsync("other"));
        var running = await host.SelectAsync(RootSelection.SealRunning, started);
        Equal(RefusalReason.StaleSelection, (await host.CommandAsync(started, "early", Kinds.Terminate, running)).Reason, "a Terminate before the first turn");
        await host.RunUntilAsync(async () => await host.ReadAsync(started) is not null);

        Equal(AdmissionOutcome.Accepted, (await host.CommandAsync(started, "pause", Kinds.Suspend)).Outcome, "a Suspend");
        Equal(new(AdmissionOutcome.Duplicate, started.Actor), await host.CommandAsync(started, "pause", Kinds.Suspend), "its repeat");
        await host.RunUntilAsync(async () => (await host.ReadAsync(started))!.Suspended);

        Equal(RefusalReason.StaleSelection, (await host.CommandAsync(other, "stop", Kinds.Terminate, running)).Reason, "a selection of another workflow");
        Equal(AdmissionOutcome.Accepted, (await host.CommandAsync(started, "stop", Kinds.Terminate, running)).Outcome, "a Terminate of a running workflow");
        await host.RunUntilAsync(async () => (await host.ReadAsync(started))!.Terminal is not null);
        Equal(new(AdmissionOutcome.Duplicate, started.Actor), await host.CommandAsync(started, "stop", Kinds.Terminate, running), "its repeat after the end");
        Equal(RefusalReason.StaleSelection, (await host.CommandAsync(started, "again", Kinds.Terminate, running)).Reason, "a Terminate of an ended workflow");

        var ended = (await host.ReadAsync(started))!.Terminal!;
        var stale = await host.SelectAsync((cursor, tenant, reference) => RootSelection.SealTerminal(cursor, tenant, reference, ended.Revision, ended.At + 1), started);
        Equal(RefusalReason.StaleSelection, (await host.CommandAsync(started, "delete", Kinds.Delete, stale)).Reason, "a Delete that selects another end");
        await host.DeleteAsync(started);
    }

    private static async Task HeldCallers(Host host)
    {
        var started = await host.StartAsync("order");
        await host.RunUntilAsync(async () => await host.ReadAsync(started) is not null);
        var running = await host.SelectAsync(RootSelection.SealRunning, started);
        for (var n = 1; n < OperatorAdmission.HeldCallerLimit; n++)
            Equal(AdmissionOutcome.Accepted, (await host.CommandAsync(started, "held-" + n, Kinds.Terminate, running, held: true)).Outcome, "command " + n);

        // Two commands that count the callers at the same time would both take the last place.
        Task<Admission>? last = null;
        await host.Store.RunAsync(async (transaction, token) =>
        {
            await transaction.FindRootAsync(Tenant, started.Actor!.Value.Id, exclusive: true, token);
            last ??= Task.Run(() => host.CommandAsync(started, "last", Kinds.Terminate, running, held: true), token);
            await Task.WhenAny(last, Task.Delay(300, token));
            That(!last.IsCompleted, "a command did not wait for the one before it");
            return true;
        }, default);
        Equal(AdmissionOutcome.Accepted, (await last!).Outcome, "the command that takes the last place");
        Equal(RefusalReason.NodeBusy, (await host.CommandAsync(started, "one too many", Kinds.Terminate, running, held: true)).Reason, "a command above the limit");
        Equal(AdmissionOutcome.Accepted, (await host.CommandAsync(started, "nobody waits", Kinds.Terminate, running)).Outcome, "a command whose caller does not wait");
    }

    private static async Task RetryFailedDelivery(Host host)
    {
        var started = await host.StartAsync("order");
        await host.SendAsync(started, "1", Probe.Fail);
        await host.RunUntilAsync(async () => (await host.ReadAsync(started))?.Park is not null);
        var park = (await host.ReadAsync(started))!.Park!;
        var stale = await host.SelectAsync((cursor, tenant, reference) => RootSelection.SealPark(cursor, tenant, reference, park.Revision, park.At + 1), started);
        Equal(RefusalReason.StaleSelection, (await host.CommandAsync(started, "retry", Kinds.Recover, stale, retry: true)).Reason, "a Recover that selects another failure");

        host.Workflows.Fails = false;
        var selection = await host.SelectAsync((cursor, tenant, reference) => RootSelection.SealPark(cursor, tenant, reference, park.Revision, park.At), started);
        Equal(AdmissionOutcome.Accepted, (await host.CommandAsync(started, "retry", Kinds.Recover, selection, retry: true)).Outcome, "a Recover");
        await host.RunUntilAsync(() => host.ReceivedBy(started).Any(message => message.Kind == Probe.Fail));
        Equal(Durable.InstanceStatus.Running, (await host.ReadAsync(started))!.Status, "the workflow after its retry");
    }

    private static async Task ScheduleControls(Host host)
    {
        Equal(new(ScheduleControlOutcome.Applied), await host.ControlAsync("unknown", 1, set: false), "a Stop of a schedule that never was");
        var set = await host.ControlAsync("daily", 2);
        That(set is { Outcome: ScheduleControlOutcome.Applied, Actor: not null }, "the first Set did not create the schedule");
        Equal(set with { Outcome = ScheduleControlOutcome.Duplicate }, await host.ControlAsync("daily", 2), "its repeat");
        Equal(set with { Outcome = ScheduleControlOutcome.Conflict }, await host.ControlAsync("daily", 2, set: false), "another control with the same revision");
        Equal(set with { Outcome = ScheduleControlOutcome.Stale }, await host.ControlAsync("daily", 1), "an older revision");
        Equal(set, await host.ControlAsync("daily", 3, set: false), "a newer Stop");
        await host.RunUntilAsync(() => host.Schedules.Received.Count == 2);
        Equal($"{Kinds.Start}, schedule.stop", string.Join(", ", host.Schedules.Received.Select(received => received.Message.Kind)), "what the schedule received");

        var refused = false;
        try { await new RootSchedules(host.Store, "another").ApplyScheduleControlAsync(ContractScopes.Bind(Tenant), "d", "daily", 4, ScheduleControlKind.Stop); }
        catch (NotSupportedException) { refused = true; }
        That(refused, "a host with another schedule actor changed the schedule");
    }

    private static async Task ConcurrentControls(Host host)
    {
        var set = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => host.ControlAsync("daily", 1)));
        Equal(1, set.Count(result => result.Outcome == ScheduleControlOutcome.Applied), "applied controls");
        Equal(7, set.Count(result => result.Outcome == ScheduleControlOutcome.Duplicate), "duplicates");
        Equal(1, set.Select(result => result.Actor).Distinct().Count(), "schedules");

        // An older control that overwrites a newer one needs a race, so give it some.
        for (var newest = 9; newest <= 41; newest += 8)
        {
            await Task.WhenAll(Enumerable.Range(newest - 7, 8).Select(revision => host.ControlAsync("daily", revision)));
            Equal(ScheduleControlOutcome.Duplicate, (await host.ControlAsync("daily", newest)).Outcome, $"the repeat of the newest control, {newest}");
        }
    }

    private static async Task Occurrences(Host host)
    {
        var schedule = (await host.ControlAsync("daily", 1)).Actor!.Value;
        var occurrences = new RootSchedules(host.Store, DeliverySide.Schedule).BindOccurrences(ContractScopes.Bind(Tenant), DeliverySide.Workflow);
        var occurrence = new AcceptedScheduleOccurrence("d", "daily", schedule, 1, "timer-1", 1_000);
        var workflow = new Elsa.Actors.Core.StartSpec(DeliverySide.Workflow, "d");

        var admitted = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => occurrences.AdmitAsync(occurrence, workflow).AsTask()));
        Equal(1, admitted.Count(admission => admission.Outcome == AdmissionOutcome.Accepted), "accepted occurrences");
        Equal(1, admitted.Select(admission => admission.Actor).Distinct().Count(), "workflows of the occurrence");
        Equal(AdmissionOutcome.Accepted, (await occurrences.AdmitAsync(occurrence with { TimerDeliveryId = "timer-2" }, workflow)).Outcome, "the next occurrence");
        Equal(RefusalReason.TargetMismatch, (await occurrences.AdmitAsync(occurrence with { Schedule = admitted[0].Actor!.Value }, workflow)).Reason, "an occurrence of no schedule");

        await host.RunUntilAsync(() => host.ReceivedBy(admitted[0]).Count == 1);
        That(!await occurrences.ConfirmRetiredAsync(occurrence, workflow, admitted[0].Actor!.Value), "a workflow that runs counts as retired");
        await host.SendAsync(admitted[0], "stop", Probe.End);
        await host.DeleteAsync(admitted[0]);
        That(await occurrences.ConfirmRetiredAsync(occurrence, workflow, admitted[0].Actor!.Value), "a deleted workflow does not count as retired");
        Equal(new(AdmissionOutcome.Duplicate, admitted[0].Actor), await occurrences.AdmitAsync(occurrence, workflow), "the occurrence after its workflow was deleted");
    }

    /// <summary>Starts the operation "order" in the caller's transaction, and returns the workflow's reference.</summary>
    private static async Task<string> CreateRootAsync(IDeliveryTransaction transaction, CancellationToken token)
    {
        var (_, root) = await RootStartAdmission.PlaceAsync(new(Tenant, "order", Host.Spec()), await transaction.ReadIssuerAsync(token), attempt: null,
            _ => Task.FromResult<string?>(null), token);
        That(await transaction.TryCreateRootAsync(Tenant, OrderDigest, root!, Window, token) is null, "the workflow was not created");
        return root!.Reference;
    }

    private static async Task<Admission> Refusal(Func<Task<Admission?>> admit)
    {
        try { return (await admit())!; }
        catch (RootAdmissionRefused refused) { return refused.Admission; }
    }

    /// <summary>The rules on one store, and an owner that runs what they admit when a case asks for it.</summary>
    private sealed class Host(DeliverySide side) : IAsyncDisposable
    {
        private IScopeActivation? _owner;

        internal IDeliveryStore Store => side.Deliveries;
        internal Probe Workflows { get; } = new(DeliverySide.Workflow);
        internal Probe Schedules { get; } = new(DeliverySide.Schedule);
        internal PreparedStartProofs Proofs { get; } = new(side.Deliveries, ContractScopes.Bind(Tenant));

        internal static StartSpec Spec(string? exclusiveKey = null) => new(DeliverySide.Workflow, "d") { ExclusiveKey = exclusiveKey };

        internal Task<Admission> StartAsync(string operation, string tenant = Tenant, TimeSpan? keepFor = null, string? exclusiveKey = null) =>
            Refusal(() => new RootStartAdmission(Store, Window, pressure: null).AdmitAsync(new(tenant, operation, Spec(exclusiveKey)) { KeepFor = keepFor }, default));

        internal Task<Admission?> StartProtectedAsync(string operation, StartSpec spec, ProtectRootStartAsync protect) =>
            new ProtectedRootAdmission(Store, Window, pressure: null).AdmitAsync(new(Tenant, operation, spec), protect, default, default);

        internal async Task<Admission> SendAsync(Admission workflow, string id, string kind = "note", string tenant = Tenant) =>
            (await new MessageAdmission(Store, Window, pressure: null).AdmitAsync(new(tenant, workflow.Actor!.Value.Id, id, kind, id), default))!;

        internal async Task<Admission> CommandAsync(Admission workflow, string operation, string kind, string? selection = null, bool held = false, bool retry = false)
        {
            var deadline = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds();
            return (await new OperatorAdmission(Store, Window, pressure: null).AdmitAsync(new(Tenant, workflow.Actor!.Value.Id, operation, kind, selection)
            {
                Reply = held ? new(Durable.ReplyTo.Of("node", Guid.NewGuid().ToString("N"), deadline), deadline) : null, RetryFailedDelivery = retry
            }, default))!;
        }

        /// <summary>Starts a workflow that waits for <paramref name="key"/>.</summary>
        internal async Task<Admission> WaitForAsync(string key, string operation, string tenant = Tenant)
        {
            var started = await StartAsync(operation, tenant);
            await SendAsync(started, key, Probe.Wait, tenant);
            await RunUntilAsync(() => ReceivedBy(started).Any(message => message.Kind == Probe.Wait));
            return started;
        }

        /// <summary>Starts a workflow and ends it.</summary>
        internal async Task<Admission> EndAsync(string operation, string tenant = Tenant)
        {
            var started = await StartAsync(operation, tenant);
            await SendAsync(started, "stop", Probe.End, tenant);
            await RunUntilAsync(() => ReceivedBy(started).Any(message => message.Kind == Probe.End));
            return started;
        }

        /// <summary>Deletes a workflow that ends or has ended.</summary>
        internal async Task DeleteAsync(Admission workflow)
        {
            await RunUntilAsync(async () => (await ReadAsync(workflow))?.Terminal is not null);
            var ended = (await ReadAsync(workflow))!.Terminal!;
            var selection = await SelectAsync((cursor, tenant, reference) => RootSelection.SealTerminal(cursor, tenant, reference, ended.Revision, ended.At), workflow);
            Equal(AdmissionOutcome.Accepted, (await CommandAsync(workflow, "delete " + workflow.Actor, Kinds.Delete, selection)).Outcome, "a Delete of the ended workflow");
            await RunUntilAsync(async () => await ReadAsync(workflow) is null);
        }

        /// <summary>What a read gives an operator who looks at the workflow.</summary>
        internal async Task<string> SelectAsync(Func<Durable.FoundationReadCursor, string, string, string> seal, Admission workflow) =>
            seal(Durable.FoundationReadCursor.For(await Store.RunAsync((transaction, token) => transaction.ReadIssuerAsync(token), default, readOnly: true)), Tenant, workflow.Actor!.Value.Id);

        internal async Task<ScheduleControlResult> ControlAsync(string key, long revision, bool set = true) =>
            await new RootSchedules(Store, DeliverySide.Schedule).ApplyScheduleControlAsync(ContractScopes.Bind(Tenant), "d", key, revision,
                set ? ScheduleControlKind.Set : ScheduleControlKind.Stop, set ? $$"""{"Revision":{{revision}},"Schedule":{},"Authority":"test"}""" : null);

        /// <summary>The workflow's checkpoint, or null when it has none.</summary>
        internal Task<RootTarget?> ReadAsync(Admission workflow) => Store.RunAsync(async (transaction, token) =>
            await transaction.FindRootAsync(Tenant, workflow.Actor!.Value.Id, exclusive: false, token) is { } root
                ? await transaction.LockTargetAsync(root, Tenant, workflow.Actor!.Value.Id, token) : null, default);

        internal IReadOnlyList<Message> ReceivedBy(Admission workflow) =>
            [.. Workflows.Received.Where(message => message.Actor == workflow.Actor).Select(message => message.Message)];

        /// <summary>Runs whatever is due.</summary>
        internal async Task RunAsync()
        {
            _owner ??= await new DurableHost([new Worker("owner", 0, side.Owner, side.Adapt(Workflows, Schedules))]).ActivateAsync(0) ??
                throw new ConformanceException("the owner could not take its partition");
            await _owner.WokenAsync(null);
            await _owner.RunAsync();
        }

        internal Task RunUntilAsync(Func<bool> done) => RunUntilAsync(() => Task.FromResult(done()));

        internal async Task RunUntilAsync(Func<Task<bool>> done)
        {
            var limit = TimeSpan.FromSeconds(10);
            for (var watch = System.Diagnostics.Stopwatch.StartNew(); !await done(); await Task.Delay(5))
            {
                That(watch.Elapsed < limit, $"the workflows did not get there; they received {string.Join(", ", Workflows.Received.Concat(Schedules.Received).Select(received => received.Message.Kind))}");
                await RunAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_owner is not null) await _owner.DisposeAsync();
        }
    }

    /// <summary>A workflow that remembers what it received. It ends or fails when a message says so.</summary>
    private sealed class Probe(string type) : IActorType
    {
        internal const string End = "end", Fail = "fail", Wait = "wait", Publish = "publish";

        public string Type => type;
        internal List<(ActorRef Actor, Message Message)> Received { get; } = [];
        internal bool Fails { get; set; } = true;
        internal ActorRef? Protected { get; set; }

        public ValueTask TurnAsync(IActorTurn turn, CancellationToken cancellationToken)
        {
            if (Fails && turn.Inbox.Any(message => message.Kind == Fail)) throw new InvalidOperationException("The message says so.");
            Received.AddRange(turn.Inbox.Select(message => (turn.Header.Ref, message)));
            foreach (var message in turn.Inbox.Where(message => message.Kind == Wait)) turn.Subscribe(message.Payload!, "wait", keep: true);
            foreach (var message in turn.Inbox.Where(message => message.Kind == Publish)) turn.Publish(Paid, message.Payload, TimeSpan.Zero);
            if (turn.Inbox.Any(message => message.Kind == End)) turn.End(ActorStatus.Finished);
            if (turn.Inbox.Any(message => message.Kind == Kinds.Terminate)) turn.End(ActorStatus.Cancelled);
            return default;
        }

        public bool Withholds(ActorHeader header) => false;
        public ValueTask<object?> ExecuteJobAsync(IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public RestorePlan RestoreWaits(ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorHeader header, string state, long now) => header.Ref == Protected;
    }
}
