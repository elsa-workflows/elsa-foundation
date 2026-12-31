using Elsa.Actors.Testing.InMemory;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

internal static class FoundationEventSendChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        const long initial = 1_700_800_000_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now) { IngressDeduplicationWindow = TimeSpan.FromMilliseconds(40) };
        var scope = ContractScopes.Bind("acme");
        var ingress = new EventIngress(store, new Requests("event-one-way"), "event-owner");
        var worker = new Worker("event-owner", 0, store, new ActorAdapter(store, new Probe()), new WorkerOptions { Monotonic = () => now - initial });
        await using var activation = (await new DurableHost([worker]).ActivateAsync(0))!;
        var start = new ActorCore.StartSpec("event-send", "one-way");
        var quiet = new ActorCore.Target.Event("quiet");
        var keep = new ActorCore.AddOptions(KeepFor: TimeSpan.FromMilliseconds(20));

        var refused = await ingress.SendAsync(scope, quiet, "~issued", "forged", keep);
        check(refused is { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.InvalidEventId } &&
            store.FoundationEvents.Count == 0, "outside event admission reserves the turn-issued id domain");
        var ephemeral = await ingress.SendAsync(scope, quiet, "quiet", "unkept", null);
        await Pump(activation);
        now++;
        await ingress.SetStartAsync(scope, quiet.CorrelationKey, "future", start);
        await Pump(activation);
        check(ephemeral.Outcome == ActorCore.AdmissionOutcome.Accepted && store.Messages.Values.All(row => row.Done),
            "a one-way send without waiters is admitted and stays unavailable to future waits unless kept");

        var retained = new ActorCore.Target.Event("retained");
        var kept = await ingress.SendAsync(scope, retained, "kept", "caught-up", keep);
        var duplicate = await ingress.SendAsync(scope, retained, "kept", "changed", keep);
        await ingress.SetStartAsync(scope, retained.CorrelationKey, "late-start", start);
        await Pump(activation);
        check(kept.Outcome == ActorCore.AdmissionOutcome.Accepted && duplicate.Outcome == ActorCore.AdmissionOutcome.Duplicate &&
            store.ReadFoundationActors(scope.Tenant).Actors.Count(item => item.Header.TypeData == "one-way") == 1,
            "a kept event without waiters catches up one later start, with its original payload");

        var live = InstanceRef.In(0, "event-live-root");
        var liveRef = store.AdmitFoundationStart(scope.Tenant, new Message("arm", live, Kinds.Start,
            Start: new StartSpec("event-send", "live", "arm", Creation: new(1, 0, "arm")), TargetCreation: 1))!;
        await Pump(activation);
        check(store.ReadFoundationActors(scope.Tenant).Actors.Any(item => item.Header.TypeData == "one-way" &&
                Json.Read<List<string>>(item.Row.State).SequenceEqual(["caught-up"])),
            "the late start processes the retained payload through the real actor adapter");

        var topic = new ActorCore.Target.Event("live");
        var first = await ingress.SendAsync(scope, topic, "reusable", "first", keep);
        await Pump(activation);
        now += 20;
        var onBoundary = await ingress.SendAsync(scope, topic, "reusable", "duplicate", keep);
        now++;
        await store.SweepAsync();
        var afterKeep = await ingress.SendAsync(scope, topic, "reusable", "after keep", keep);
        now += 20;
        var beforeSweep = await ingress.SendAsync(scope, topic, "reusable", "premature", keep);
        await store.SweepAsync();
        var second = await ingress.SendAsync(scope, topic, "reusable", "second", keep);
        await Pump(activation);
        check(first.Outcome == ActorCore.AdmissionOutcome.Accepted && second.Outcome == ActorCore.AdmissionOutcome.Accepted &&
            onBoundary.Outcome == ActorCore.AdmissionOutcome.Duplicate && beforeSweep.Outcome == ActorCore.AdmissionOutcome.Duplicate &&
            afterKeep is { Outcome: ActorCore.AdmissionOutcome.Duplicate, Publication.Status: ActorCore.PublicationStatus.Matched } &&
            afterKeep.Publication.Incarnation == first.Publication?.Incarnation && second.Publication!.Incarnation != first.Publication?.Incarnation &&
            Json.Read<List<string>>(store.ReadFoundationActor(scope.Tenant, liveRef).Actor!.Row.State).SequenceEqual(["first", "second"]),
            "an expired publication stays the receipt until sweep and its old match cannot suppress the new delivery");
    }

    public static async Task SubscriptionLifecycle(Action<bool, string> check)
    {
        const long now = 1_701_500_000_000;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("acme");
        ActorCore.IIngress edge = new InMemoryIngress(store, new Requests("subscription-check"), "subscription-check");
        var actor = new Probe();
        var worker = new Worker("subscription-check", 0, store, new ActorAdapter(store, actor), new WorkerOptions { Monotonic = () => 0 });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var scenarios = new[] { ("remove", InstanceStatus.Running), ("park", InstanceStatus.Faulted),
            ("end", InstanceStatus.Finished) };
        var subjects = new Dictionary<string, ActorCore.ActorRef>();
        foreach (var (action, _) in scenarios)
        {
            await edge.SendAsync(scope, new ActorCore.Target.Event(action), "earlier", "ignored", "earlier",
                new(KeepFor: TimeSpan.FromMinutes(1)));
            await Pump(owner);
            var spec = new ActorCore.StartSpec(actor.Type, action, "twice");
            subjects.Add(action, (await edge.SendAsync(scope, new ActorCore.Target.Start(spec), action, ActorCore.Kinds.Start)).Actor!.Value);
        }
        await Pump(owner);
        check(store.Subscriptions.Count == 3 && subjects.Values.All(subject => Results(subject).Count == 0),
            "same-wait registration is idempotent and ordinary waits skip events kept before registration");

        foreach (var (action, _) in scenarios)
            await edge.SendAsync(scope, new ActorCore.Target.Event(action), "before", "ignored", "before");
        await Pump(owner);
        check(subjects.Values.All(subject => Results(subject).SequenceEqual(["before"])),
            "an event committed after registration reaches each live wait once");

        foreach (var (action, _) in scenarios)
            await edge.SendAsync(scope, new ActorCore.Target.Ref(subjects[action]), action, "wait-" + action);
        await Pump(owner);
        foreach (var (action, status) in scenarios)
        {
            var subject = subjects[action];
            var row = Row(subject);
            await edge.SendAsync(scope, new ActorCore.Target.Event(action), "after", "ignored", "after");
            await Pump(owner);
            check(row.Status == status && Results(subject).SequenceEqual(["before"]) &&
                store.Subscriptions.All(wait => wait.Instance != row.Id) &&
                store.Messages.Values.All(item => item.Message.Target.Id != row.Id || item.Message.Payload != "after"),
                $"wait-{action} removes the subscription at commit and later publication cannot queue a delivery");
        }

        var topic = new ActorCore.Target.Event("start");
        var start = new ActorCore.StartSpec(actor.Type, "started-by-event");
        await edge.SetStartAsync(scope, topic.CorrelationKey, "only", start);
        await edge.SendAsync(scope, topic, "on", "ignored", "on");
        await Pump(owner);
        await edge.SetStartAsync(scope, topic.CorrelationKey, "only", null);
        await edge.SendAsync(scope, topic, "off", "ignored", "off");
        await Pump(owner);
        var spawned = store.ReadFoundationActors(scope.Tenant).Actors.Where(item => item.Header.TypeData == "started-by-event").ToArray();
        check(spawned is [var only] && Json.Read<List<string>>(only.Row.State).SequenceEqual(["on"]),
            "only the event published while the start subscription exists starts an actor");

        InstanceRow Row(ActorCore.ActorRef subject) => store.ReadFoundationActor(scope.Tenant, subject.Id).Actor!.Row;
        List<string> Results(ActorCore.ActorRef subject) => Json.Read<List<string>>(Row(subject).State);
    }

    internal static async Task CheckPagedPublication(Action<bool, string> check)
    {
        await CheckConcurrentAdmission(check);
        await CheckMatchOrder(check);
        await CheckPage(check, byteCut: false, loseAfter: null);
        await CheckPage(check, byteCut: true, loseAfter: null);
        await CheckPage(check, byteCut: false, loseAfter: null, largeStart: true);
        await CheckPage(check, byteCut: false, loseAfter: false);
        await CheckPage(check, byteCut: false, loseAfter: true);
        await CheckDeadLetter(check);
        await CheckAlreadyDeliveredPage(check);
    }

    internal static async Task StartRegistrationCatchUp(Action<bool, string> check)
    {
        foreach (var outcome in new[] { "takeover", "remove", "exhausted" })
            await Run(outcome);
        await CheckRegistrarPage(check);
        await CheckRegistrarDuplicates(check);

        async Task Run(string outcome)
        {
            const long initial = 1_701_511_000_000;
            var now = initial;
            var store = new InMemoryStore(1, () => now)
            {
                IngressDeduplicationWindow = TimeSpan.FromMilliseconds(10)
            };
            var scope = ContractScopes.Bind("start-catch-up");
            var actor = new Probe();
            var wire = new CountingStore(store, () => { }, (batch, landed) =>
            {
                if (!landed && outcome == "exhausted" && batch.Turns is
                    [{ FoundationCatchUpStep: { } key }] && store.Messages[key].Message.ParkCatchUp is { Starts: true })
                    throw new StoreException(Failure.Definite, "fixture refuses the registrar's catch-up page");
            });
            Worker Owner(string node) => new(node, 0, wire, new ActorAdapter(store, actor),
                new WorkerOptions { Monotonic = () => 0, MaxAttempts = 2 });
            var worker = Owner("first-registrar");
            await using var first = (await new DurableHost([worker]).ActivateAsync(0))!;
            var edge = new InMemoryIngress(store, new Requests(worker.Node), worker.Node);
            var start = new ActorCore.StartSpec(actor.Type, "registered");
            const string key = "late";
            await edge.SendAsync(scope, new ActorCore.Target.Event(key), "owed", "ignored", "owed",
                new(KeepFor: TimeSpan.FromMilliseconds(100)));
            await Pump(first);
            now += 10;
            await edge.SetStartAsync(scope, key, "starter", start);
            await edge.SetStartAsync(scope, key, "starter", start);
            var registration = store.Subscriptions.SingleOrDefault();
            var ticket = store.Messages.Values.SingleOrDefault(row => row.Message.ParkCatchUp is not null)?.Message;
            var captured = registration is { FoundationKeepsEvents: true, FoundationRegisteredAt: initial + 10, FoundationIncarnation: { } incarnation } &&
                ticket is { HasIssuedTicket: true, ParkCatchUp: { Starts: true, Entitlement: initial + 10 } } &&
                ticket.Id == FoundationEventIdentity.StartCatchUpId(registration, incarnation) && Actors().Count == 0 &&
                store.Messages.Values.All(row => row.Message.Kind is not (Kinds.Event or Kinds.Start));
            check(captured, $"{outcome}: start acceptance writes one ticket and registration before any subscriber work");
            if (!captured) return;

            now = initial + 110;
            if (outcome == "remove") await edge.SetStartAsync(scope, key, "starter", null);
            await store.SweepAsync();
            check(store.FoundationEvents.Count == (outcome == "remove" ? 0 : 1),
                $"{outcome}: sweep only protects the expired event while its registrar coverage is live");
            await first.DisposeAsync();
            var successor = Owner("successor-registrar");
            await using var next = (await new DurableHost([successor]).ActivateAsync(0))!;
            await Pump(next);
            if (outcome == "takeover")
            {
                check(Actors().ToArray() is [var started] && Json.Read<List<string>>(started.Row.State).SequenceEqual(["owed"]) &&
                    store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
                    "after takeover the start consumes one canonical creator and applies its expired event once");
                var eventDelivery = store.Messages.Values.SingleOrDefault(row => row is { Done: true, Message.Kind: Kinds.Event });
                var duplicate = await edge.SendAsync(scope, new ActorCore.Target.Event(key), "owed", "ignored", "replacement",
                    new(KeepFor: TimeSpan.FromMilliseconds(100)));
                await Pump(next);
                check(eventDelivery is { Message: { Payload: null, StoredEnvelope: null, Start: null } } &&
                    duplicate is { Outcome: ActorCore.AdmissionOutcome.Duplicate, Publication.Status: ActorCore.PublicationStatus.Matched } &&
                    Actors().Count == 1 && Json.Read<List<string>>(Actors().Single().Row.State).SequenceEqual(["owed"]),
                    "the consumed event start keeps its duplicate receipt and actor after dropping the delivery payload");
                return;
            }
            if (outcome == "remove")
            {
                check(store.Subscriptions.Count == 0 && Actors().Count == 0 && store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
                    "the cancelled registrar reaches an empty page and creates no actor");
                return;
            }

            await store.SweepAsync();
            await edge.SetStartAsync(scope, key, "starter", start);
            check(store.FoundationEvents.Count == 0 && Actors().Count == 0 && store.Subscriptions.Single() == registration &&
                store.Messages.Values.SingleOrDefault(row => row.Message.ParkCatchUp is not null) is
                    { Done: true, ParkDeadLetter: true, Attempts: 2 } dead && dead.Message.InboxKey == ticket!.InboxKey,
                "failed registrar steps release sweep coverage and leave one dead letter across a repeated registration");

            IReadOnlyList<InMemoryStore.ActorCheckpoint> Actors() => store.ReadFoundationActors(scope.Tenant).Actors;
        }
    }

    private static async Task CheckRegistrarDuplicates(Action<bool, string> check)
    {
        const long now = 1_701_511_020_000;
        const int count = 12;
        const int megabyte = 1_024 * 1_024;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("registrar-duplicates");
        var edge = new EventIngress(store, new Requests("registrar"), "caller");
        var actor = new Probe();
        var payload = new string('x', megabyte);
        for (var index = 0; index < count; index++)
            await edge.SendAsync(scope, new("signal"), $"event-{index:D2}", payload, new(KeepFor: TimeSpan.FromMinutes(1)));
        await edge.SetStartAsync(scope, "signal", "starter", new(actor.Type, "duplicates"));
        var before = 0L;
        var allocated = -1L;
        var thread = 0;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (batch.Turns is not [{ FoundationCatchUpStep: not null, FoundationPublicationSequence: null }]) return;
            if (!landed)
            {
                thread = Environment.CurrentManagedThreadId;
                before = GC.GetAllocatedBytesForCurrentThread();
            }
            else if (thread == Environment.CurrentManagedThreadId)
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        });
        var worker = new Worker("registrar-duplicates", 0, wire, new ActorAdapter(store, actor),
            new WorkerOptions { Monotonic = () => 0 });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        for (var index = 0; index < count; index++) await Step(worker);
        var beforeRegistrar = Creators();
        await Step(worker);
        check(beforeRegistrar == count && Creators() == count && allocated is >= 0 and < megabyte &&
            store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
            "the registrar settles twelve previously delivered megabyte events in one page without framing their payloads again");

        int Creators() => store.Messages.Values.Count(row => row.Message.InboxScope == InboxKey.EventCreatorScope);
    }

    private static async Task CheckRegistrarPage(Action<bool, string> check)
    {
        const long now = 1_701_511_010_000;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("registrar-page");
        var edge = new EventIngress(store, new Requests("registrar-page"), "caller");
        var actor = new Probe();
        const int count = ParkLimits.PageRows + 1;
        for (var index = 0; index < count; index++)
            await EventRouting.PublishAsync(store, new EventRow(scope.Tenant + "_late", $"event-{index:D3}", "owed", now + 100)
                { Tenant = scope.Tenant });
        await edge.SetStartAsync(scope, "late", "starter", new(actor.Type, "paged"));

        CommitBatch? oldPage = null;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (landed && batch.Turns is [{ FoundationCatchUpStep: not null }]) oldPage ??= batch;
        });
        Worker Owner(string node) => new(node, 0, wire, new ActorAdapter(store, actor), new WorkerOptions { Monotonic = () => 0 });
        var worker = Owner("registrar-first");
        await using var first = (await new DurableHost([worker]).ActivateAsync(0))!;
        await Step(worker);
        var prefix = store.Messages.Values.SingleOrDefault(row => row.Message.ParkCatchUp is not null);
        check(oldPage is not null && prefix?.Message.ParkCatchUp is { Page: 1, After.Event: "event-169" } &&
            Births() == ParkLimits.PageRows,
            "the registrar commits 170 creator and delivery pairs with its exact successor cursor");
        if (oldPage is null) return;

        await first.DisposeAsync();
        var successor = Owner("registrar-later");
        await using var next = (await new DurableHost([successor]).ActivateAsync(0))!;
        var late = await store.CommitAsync(oldPage);
        await Step(successor);
        check(!late.Landed && Births() == count && store.Messages.Values.Count(row => row.Message.Kind == Kinds.Event) == count &&
            store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
            "takeover fences the old page and emits only the one previously uncommitted creator and delivery");

        int Births() => store.Messages.Values.Count(row => row.Message.InboxScope == InboxKey.EventCreatorScope);
    }

    internal static async Task KeepingSubscription(Action<bool, string> check)
    {
        const long initial = 1_701_510_000_000;
        var now = initial;
        const string key = "keeping";
        var store = new InMemoryStore(1, () => now)
        {
            IngressDeduplicationWindow = TimeSpan.FromMilliseconds(10)
        };
        var scope = ContractScopes.Bind("keeping-scope");
        var actor = new Probe();
        var edge = new InMemoryIngress(store, new Requests("keeping-wait"), "keeping-wait");
        Worker Owner(string node) => new(node, 0, store, new ActorAdapter(store, actor), new WorkerOptions { Monotonic = () => 0 });
        var worker = Owner("keeping-wait");
        await using var first = (await new DurableHost([worker]).ActivateAsync(0))!;
        var started = await edge.SendAsync(scope, new ActorCore.Target.Start(new(actor.Type, key)), "actor", ActorCore.Kinds.Start);
        var target = new ActorCore.Target.Ref(started.Actor!.Value);
        await Pump(first);

        await Publish(key, "owed", 100);
        await Publish("uncovered", "later-horizon", 110);
        await Pump(first);
        now++;
        await Turn("register", "wait-keep");
        var registration = store.Subscriptions.SingleOrDefault();
        var ticket = store.Messages.Values.SingleOrDefault(row => row.Message.ParkCatchUp is not null);
        var opened = registration is { FoundationKeepsEvents: true, FoundationRegisteredAt: initial + 1, FoundationIncarnation: not null } &&
            ticket is { Done: false, Message: { HasIssuedTicket: true, ParkCatchUp.Entitlement: initial + 1 } };
        check(opened, "a keeping subscription stamps its first registration and commits one entitled meet ticket with it");
        if (!opened) return;

        now++;
        await Turn("duplicate", "wait-keep");
        check(store.Subscriptions.Single() == registration &&
            store.Messages.Values.Single(row => row.Message.ParkCatchUp is not null) == ticket &&
            store.ReadCatchUpCoverageCount(new(registration!.Instance, registration.Creation)) == 1,
            "repeated registrations in the same and in a later turn keep one incarnation, its stamp and its meet ticket");

        now = initial + 111;
        await store.SweepAsync();
        check(store.FoundationEvents.Values.Select(row => row.Id).SequenceEqual(["owed"]),
            "coverage holds the owed event while the sweep removes an uncovered event and advances the horizon");
        await first.DisposeAsync();
        worker = Owner("keeping-successor");
        await using var successor = (await new DurableHost([worker]).ActivateAsync(0))!;
        await Pump(successor);
        check(Observed().SequenceEqual(["owed"]) && store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
            "the successor finishes the committed catch-up and delivers the expired owed event once");

        await Turn("remove", "wait-remove");
        check(store.Subscriptions.Count == 0, "unsubscribing removes the covered incarnation");
        now = initial + 50;
        await successor.DisposeAsync();
        worker = Owner("keeping-backstep");
        await using var latest = (await new DurableHost([worker]).ActivateAsync(0))!;
        await Publish(key, "below-horizon", 30);
        await Pump(latest);
        await Turn("register-again", "wait-keep");
        check(store.Subscriptions.SingleOrDefault() is { FoundationRegisteredAt: initial + 50 } replacement &&
            replacement.FoundationIncarnation != registration!.FoundationIncarnation &&
            store.FoundationEvents.Values.Any(row => row.Id == "below-horizon" && row.KeepUntil == initial + 80) &&
            store.Messages.Values.SingleOrDefault(row => row.Message.ParkCatchUp is not null) is
                { Message.ParkCatchUp.Entitlement: initial + 111 },
            "a new incarnation after clock rollback cannot claim events at or below the recorded horizon");
        await Pump(latest);
        check(Observed().SequenceEqual(["owed"]) && store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
            "the later incarnation completes without replaying the old publication or claiming an event behind the horizon");

        await Turn("repeat-at-cap", "keep-and-send-at-cap");
        check(Checkpoint().Status == InstanceStatus.Running && store.Subscriptions.Count == 1 &&
            store.Messages.Values.Count(row => row.Message.Kind == "batch-at-cap") == FoundationMetadataLimits.MaxTurnSends &&
            store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
            "the existing keeping wait permits a full send turn because it creates no meet ticket");
        await Turn("new-at-cap", "keep-and-send-at-cap", "new");
        check(Checkpoint().Status == InstanceStatus.Faulted && store.Subscriptions.Count == 0 &&
            store.Messages.Values.Count(row => row.Message.Kind == "batch-at-cap") == FoundationMetadataLimits.MaxTurnSends &&
            store.Messages.Values.All(row => row.Message.ParkCatchUp is null),
            "the first keeping registration's meet ticket counts toward the cap and aborts the over-limit batch whole");

        async Task Publish(string topic, string id, long keep) =>
            _ = await edge.SendAsync(scope, new ActorCore.Target.Event(topic), id, "ignored", id,
                new(KeepFor: TimeSpan.FromMilliseconds(keep)));

        InstanceRow Checkpoint() => store.ReadFoundationActor(scope.Tenant, target.Actor.Id).Actor!.Row;
        List<string> Observed() => Json.Read<List<string>>(Checkpoint().State);

        async Task Turn(string id, string kind, string? payload = null)
        {
            await edge.SendAsync(scope, target, id, kind, payload);
            await worker.PollAsync();
            await worker.LoadAsync();
            await worker.FlushAsync();
            worker.RunTurn(store.FoundationTarget(scope.Tenant, target.Actor.Id)!.Id);
            await worker.FlushAsync();
        }
    }

    internal static async Task KeepingSubscriptionBatch(Action<bool, string> check)
    {
        const long now = 1_701_510_100_000;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("keeping-batch");
        var probe = new Probe();
        var edge = new InMemoryIngress(store, new Requests("keeping-batch"), "keeping-batch");
        var worker = new Worker("keeping-batch", 0, store, new ActorAdapter(store, probe), new WorkerOptions { Monotonic = () => 0 });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var started = await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "batch")), "actor", ActorCore.Kinds.Start);
        await Pump(owner);
        var previous = store.ReadFoundationActor(scope.Tenant, started.Actor!.Value.Id).Actor!.Row;
        var fence = worker.Fences.Single();
        var rowless = new TurnCommit(previous.Id, null, null, [], [], [], [], [], "[]");
        var wait = new SubscriptionRow(scope.Tenant + "_key", previous.Id, "wait", Creation: previous.Creation)
            { Tenant = scope.Tenant, FoundationKeepsEvents = true };
        var next = previous with { Revision = previous.Revision + 1 };
        var registering = new TurnCommit(previous.Id, next, previous.Revision, [], [], [], [wait], [], "[]");
        try
        {
            var answer = await store.CommitAsync(new(0, fence.Epoch, fence.Position, Defaults.Lease, false, [rowless, registering], [], []));
            check(answer.Landed && store.Partitions[0].Position == fence.Position + 2 && store.Instances[previous.Id] == next &&
                store.Subscriptions.Count == 1 && store.Messages.Values.Count(row => row.Message.ParkCatchUp is not null) == 1,
                "only the checkpoint turn writes the meet plan when a rowless sibling shares its instance");
        }
        catch (ArgumentException)
        {
            check(false, "only the checkpoint turn writes the meet plan when a rowless sibling shares its instance");
            return;
        }

        var partition = store.Partitions[0];
        foreach (var all in new[] { false, true })
        {
            var original = store.Subscriptions.Single();
            var removal = all ? rowless with { Unsubscribe = true } : rowless with { Unsubscribed = [wait] };
            var saved = store.Instances[previous.Id];
            var write = registering with { Expected = saved.Revision, Row = saved with { Revision = saved.Revision + 1 } };
            var answer = await store.CommitAsync(new(0, fence.Epoch, partition.Position, Defaults.Lease, false, [removal, write], [], []));
            check(answer.Landed && store.Subscriptions.ToArray() is [var replacement] &&
                replacement.FoundationIncarnation != original.FoundationIncarnation && replacement.Wait == original.Wait &&
                store.Messages.Values.Any(message => message.Message.Id.EndsWith($"#{saved.Revision + 1}.keep", StringComparison.Ordinal)),
                all ? "a checkpoint registers a fresh wait after an earlier batch turn clears all waits" :
                    "a checkpoint registers a fresh wait after an earlier batch turn removes the exact wait");
            if (store.Subscriptions.Count != 1) return;
        }

        var typed = wait with { Key = scope.Tenant + "_mixed" };
        var raw = typed with { Tenant = null, FoundationKeepsEvents = false, Creation = 0 };
        var addRaw = rowless with { Subscribed = [raw] };
        var addTyped = Add(typed);
        await RefusesWithoutWrites([addRaw, addTyped], "the batch refuses an exact raw key that precedes the typed keeping wait");
        await RefusesWithoutWrites([addTyped, addRaw], "the batch refuses an exact raw key that follows the typed keeping wait");
        await RefusesWithoutWrites([addTyped with { Subscribed = [raw, typed] }],
            "a single checkpoint refuses raw then typed registration at one exact slot");
        await RefusesWithoutWrites([addTyped with { Subscribed = [typed, raw] }],
            "a single checkpoint refuses typed then raw registration at one exact slot");

        var otherKey = typed with { Key = scope.Tenant + "_MIXED" };
        var combined = await store.CommitAsync(new(0, fence.Epoch, partition.Position, Defaults.Lease, false, [addRaw, Add(otherKey)], [], []));
        check(combined.Landed && store.Subscriptions.Contains(raw) && store.Subscriptions.Contains(otherKey),
            "a raw and a scoped registration whose keys differ in case only stay separate");
        await RefusesWithoutWrites([rowless with { Unsubscribed = [otherKey] }, Add(typed)],
            "removing another scoped wait first does not free the raw slot for a scoped insert");

        var transferRaw = raw with { Key = scope.Tenant + "_transfer" };
        var transferTyped = typed with { Key = transferRaw.Key };
        await store.SubscribeAsync(transferRaw);
        var enter = await store.CommitAsync(new(0, fence.Epoch, partition.Position, Defaults.Lease, false,
            [rowless with { Unsubscribed = [transferRaw] }, Add(transferTyped)], [], []));
        check(enter.Landed && store.Subscriptions.Single(wait => wait.Key == transferRaw.Key) is
            { Tenant: not null, FoundationIncarnation: not null }, "a preceding raw removal frees the exact slot for the scoped wait");
        var leave = await store.CommitAsync(new(0, fence.Epoch, partition.Position, Defaults.Lease, false,
            [rowless with { Unsubscribed = [transferTyped] }, rowless with { Subscribed = [transferRaw] }], [], []));
        check(leave.Landed && store.Subscriptions.Single(wait => wait.Key == transferRaw.Key) == transferRaw,
            "a preceding scoped removal frees the exact slot for a raw wait");

        TurnCommit Add(SubscriptionRow subscription)
        {
            var saved = store.Instances[previous.Id];
            return registering with { Expected = saved.Revision, Row = saved with { Revision = saved.Revision + 1 }, Subscribed = [subscription] };
        }

        async Task RefusesWithoutWrites(IReadOnlyList<TurnCommit> turns, string name)
        {
            var saved = store.Instances[previous.Id];
            var position = partition.Position;
            var waits = store.Subscriptions.ToArray();
            var tickets = store.Messages.Count;
            var refused = false;
            try { await store.CommitAsync(new(0, fence.Epoch, position, Defaults.Lease, false, turns, [], [])); }
            catch (StoreException error) when (error.Failure == Failure.Definite) { refused = true; }
            check(refused && store.Instances[previous.Id] == saved && partition.Position == position &&
                store.Subscriptions.Count == waits.Length && waits.All(wait => store.Subscriptions.Contains(wait)) &&
                store.Messages.Count == tickets, name);
        }
    }

    private static async Task CheckMatchOrder(Action<bool, string> check)
    {
        var now = 1_702_200_020_000L;
        var incarnation = 0;
        var store = new InMemoryStore(2, () => now) { NewPublicationIncarnation = () => Incarnation(++incarnation) };
        var scope = ContractScopes.Bind("publication-order");
        var ingress = new InMemoryIngress(store, new Requests("order"), "order");
        var events = new EventIngress(store, new Requests("publish-order"), "order");
        var left = StartWait(0, "left");
        var right = StartWait(1, "right");
        var workers = Enumerable.Range(0, 2).Select(partition => new Worker("order", partition, store,
            new ActorAdapter(store, new Probe()), new WorkerOptions { Monotonic = () => 0 })).ToArray();
        await using var firstOwner = (await new DurableHost([workers[0]]).ActivateAsync(0))!;
        await using var secondOwner = (await new DurableHost([workers[1]]).ActivateAsync(1))!;
        await Pump(firstOwner);
        await Pump(secondOwner);

        var first = EventId(0, Incarnation(1));
        var second = EventId(1, Incarnation(2));
        var a = await events.SendAsync(scope, new("live"), first, new string('A', 3 * 1_024 * 1_024), null);
        now++;
        var b = await events.SendAsync(scope, new("live"), second, "B", null);
        check(a is { Outcome: ActorCore.AdmissionOutcome.Accepted, Publication.Status: ActorCore.PublicationStatus.Pending } &&
            b is { Outcome: ActorCore.AdmissionOutcome.Accepted, Publication.Status: ActorCore.PublicationStatus.Pending } &&
            !store.Messages.Values.Any(row => row.Message.Kind == Kinds.Event),
            "accepted receipts precede match commits for both independent publications");

        await Step(workers[0]); // A reaches left, then stops at the byte allowance.
        await Step(workers[1]); // B reaches both waits before A can reach right.
        await Step(workers[0]); // A reaches right.
        await Pump(firstOwner);
        await Pump(secondOwner);
        check(PayloadOrder(left).SequenceEqual(['A', 'B']) && PayloadOrder(right).SequenceEqual(['B', 'A']),
            "each wait observes publication match commit order across overlapping pages and independent publishers");

        await ingress.SendAsync(scope, new ActorCore.Target.Ref(left), "relay", "send-direct-pair", right.Id);
        await Pump(firstOwner);
        await Pump(secondOwner);
        check(PayloadOrder(right).Where(payload => payload is 'X' or 'Y').SequenceEqual(['X', 'Y']),
            "the same actor's direct sends to one target stay in authored FIFO order");

        ActorCore.ActorRef StartWait(int partition, string name)
        {
            var target = InstanceRef.In(partition, name);
            var reference = store.AdmitFoundationStart(scope.Tenant, new Message(name, target, Kinds.Start,
                Start: new("event-send", "live", "twice", Creation: new(1, 0, name)), TargetCreation: 1));
            return new(reference ?? throw new InvalidOperationException("The test wait was not admitted."));
        }

        IEnumerable<char> PayloadOrder(ActorCore.ActorRef actor) =>
            Json.Read<List<string>>(store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!.Row.State).Select(payload => payload[0]);

        string EventId(int partition, Guid identity) => Enumerable.Range(0, 32).Select(i => $"{partition}-{i}").First(id =>
            InstanceRef.Spread(FoundationEventIdentity.PublishId(new(scope.Tenant + "_live", id, null, now), identity), 2) == partition);

        static Guid Incarnation(int id) => new(id, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
    }

    private static async Task CheckConcurrentAdmission(Action<bool, string> check)
    {
        const long now = 1_702_200_010_000;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("publication-race");
        var edge = new EventIngress(store, new Requests("race"), "race");
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ActorCore.Admission> Publish(string payload) => Task.Run(async () =>
        {
            await ready.Task;
            return await edge.SendAsync(scope, new("Topic"), "E", payload, null);
        });
        var first = Publish("first");
        var second = Publish("second");
        ready.SetResult();
        var receipts = await Task.WhenAll(first, second);
        var original = store.FoundationEvents.Values.Single();
        check(receipts.Count(result => result.Outcome == ActorCore.AdmissionOutcome.Accepted) == 1 &&
            receipts.Count(result => result.Outcome == ActorCore.AdmissionOutcome.Duplicate) == 1 &&
            receipts[0].Publication == receipts[1].Publication && receipts[0].Publication?.EventId == original.Id &&
            original.Payload == (receipts[0].Outcome == ActorCore.AdmissionOutcome.Accepted ? "first" : "second") && store.Messages.Count == 1,
            "concurrent first submissions leave one ticket and answer with the winner's incarnation");
        var otherKey = await edge.SendAsync(scope, new("topic"), "E", "other key", null);
        var otherId = await edge.SendAsync(scope, new("Topic"), "e", "other id", null);
        check(otherKey.Outcome == ActorCore.AdmissionOutcome.Accepted && otherId.Outcome == ActorCore.AdmissionOutcome.Accepted &&
            store.FoundationEvents.Count == 3 && store.Messages.Count == 3,
            "a correlation key or an event id that differs in case only is another event");
    }

    private static async Task CheckPage(Action<bool, string> check, bool byteCut, bool? loseAfter, bool largeStart = false)
    {
        const long start = 1_702_200_000_000;
        var now = start;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("broadcast");
        var edge = new EventIngress(store, new Requests("publisher"), "publisher");
        var count = byteCut ? 2 : ParkLimits.PageRows + 1;
        var firstSize = byteCut ? 1 : ParkLimits.PageRows;
        var typeData = largeStart ? new string('z', FoundationMetadataLimits.TypeDataBytes) : "subscriber";
        for (var i = count - 1; i >= 0; i--)
            await edge.SetStartAsync(scope, "Signal", $"wait-{i:D3}", new("event-send", typeData));
        await DrainEmptyRegistrations(store, count);
        var payload = byteCut ? new string('x', ParkRecoveryCredit.LimitBytes) : largeStart ? new string('x', 16 * 1_024) : "intact";
        var accepted = await edge.SendAsync(scope, new("Signal"), "Event", payload, new(KeepFor: TimeSpan.Zero));
        var duplicate = await edge.SendAsync(scope, new("Signal"), "Event", "replacement", null);
        var evt = store.FoundationEvents.Values.Single();
        var ticket = store.Messages.Values.Single();
        var key = ticket.Message.InboxKey;
        check(accepted is { Outcome: ActorCore.AdmissionOutcome.Accepted, Publication.Status: ActorCore.PublicationStatus.Pending } &&
              duplicate is { Outcome: ActorCore.AdmissionOutcome.Duplicate, Publication: { CorrelationKey: "Signal", EventId: "Event" } } &&
              accepted.Publication == duplicate.Publication && evt.FoundationAcceptedAt == now && evt.KeepUntil == now &&
              ticket.Message.Payload is null && evt.FoundationPublishTicket == key &&
              key.Id == FoundationEventIdentity.PublishId(evt, evt.FoundationIncarnation!.Value),
            "outside admission atomically stores one event and one payload-free issued ticket with the original receipt");

        CommitBatch? firstRequest = null;
        CommitBatch? firstReservation = null;
        var lost = false;
        var lateRefused = false;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (!landed && batch.Trial.Contains(key)) firstReservation ??= batch;
            if (batch.Turns is not [{ FoundationPublicationSequence: not null, FoundationCatchUpStep: not null }]) return;
            if (loseAfter == landed && !lost)
            {
                lost = true;
                throw new StoreException(Failure.Unknown, "publisher page outcome unavailable");
            }
            if (landed) return;
            if (firstRequest is null) firstRequest = batch;
            else if (loseAfter is null && !lateRefused)
                try { _ = store.CommitAsync(firstRequest).Result; }
                catch (StoreException error) when (error.Failure == Failure.Definite) { lateRefused = true; }
        });
        Worker NewWorker() => new("publisher", 0, wire, new ActorAdapter(store, new Probe()),
            new WorkerOptions { Monotonic = () => now - start, MaxAttempts = 2 });
        var worker = NewWorker();
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        await Step(worker);

        var front = store.Messages[key];
        if (loseAfter == false)
            check(lost && !worker.Owns && Deliveries() == 0 && front is { Attempts: 0, Trial: > 0, Message.FoundationPublish.After: null },
                "a lost page before its commit preserves just the reserved current ticket");
        else if (largeStart)
        {
            var written = Deliveries();
            var actualContent = store.Messages.Values.Sum(row => (row.Message.Payload?.Length ?? 0L) + (row.Message.Start?.Definition.Length ?? 0L));
            check(written is > 0 and < ParkLimits.PageRows && actualContent <= ParkRecoveryCredit.LimitBytes &&
                front.Message.FoundationPublish?.After?.Wait == $"wait-{written - 1:D3}",
                "the byte cut counts stored start TypeData alongside every event payload");
        }
        else
            check(Deliveries() == firstSize && front is { Done: false, Attempts: 0, Trial: 0, Message.FoundationPublish.After: { } cursor } &&
                cursor.Wait == $"wait-{firstSize - 1:D3}" && front.Seq != ticket.Seq,
                byteCut ? "one delivery above 4 MiB makes singleton progress" : "one page commits exactly the 170 indexed pairs and advances its cursor");

        if (loseAfter is null)
        {
            var oldReservationRefused = false;
            try { await store.CommitAsync(firstReservation!); }
            catch (StoreException error) when (error.Failure == Failure.Definite) { oldReservationRefused = true; }
            check(oldReservationRefused && front is { Seen: 0, Trial: 0, Attempts: 0 },
                "a late reservation for the old sequence cannot mark the next page seen or charge it on takeover");
        }

        now++;
        await store.SweepAsync();
        check(store.FoundationEvents.Count == 1, "sweep preserves the source past its keep window while its page is pending");
        if (loseAfter.HasValue)
        {
            await owner.DisposeAsync();
            worker = NewWorker();
            await using var successor = (await new DurableHost([worker]).ActivateAsync(0))!;
            check(lost && store.Messages[key] is { Trial: 0 } reloaded && reloaded.Attempts == (loseAfter.Value ? 0 : 1),
                "takeover charges only a reserved page that did not land");
            await Finish(worker);
        }
        else
        {
            await Finish(worker);
            check(lateRefused, "a late first page is refused after the same ticket's next attempt is reserved");
        }
        var done = await edge.SendAsync(scope, new("Signal"), "Event", null, null);
        check(Deliveries() == count && store.Messages.Values.Count(row => row.Message.InboxScope == InboxKey.EventCreatorScope) == count &&
              store.Messages[key].Done && done.Publication is { Status: ActorCore.PublicationStatus.Matched } &&
              done.Publication.Incarnation == accepted.Publication!.Incarnation,
            "the completed broadcast stores one creator and delivery per wait and retains its matched receipt");

        int Deliveries() => store.Messages.Values.Count(row => row.Message.Kind == Kinds.Event);
        static async Task Finish(Worker worker)
        {
            for (var step = 0; step < 4; step++) await Step(worker);
        }
    }

    private static async Task CheckDeadLetter(Action<bool, string> check)
    {
        const long start = 1_702_200_020_000;
        var now = start;
        var store = new InMemoryStore(1, () => now) { IngressDeduplicationWindow = TimeSpan.FromMilliseconds(20) };
        var scope = ContractScopes.Bind("broadcast-dead-letter");
        var edge = new EventIngress(store, new Requests("publisher"), "publisher");
        await edge.SetStartAsync(scope, "live", "wait", new("event-send", "receiver"));
        await DrainEmptyRegistrations(store, 1);
        var published = await edge.SendAsync(scope, new("live"), "stalled", "skip", null);
        var failedKey = store.FoundationEvents.Values.Single().FoundationPublishTicket!.Value;
        await edge.SendAsync(scope, new("live"), "healthy", "deliver", null);
        CommitBatch? firstFailure = null;
        var oldAttemptRefused = false;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (landed || batch.Turns is not [{ FoundationCatchUpStep: { } key }] || key != failedKey) return;
            if (firstFailure is null) firstFailure = batch;
            else
                try { _ = store.CommitAsync(firstFailure).Result; }
                catch (StoreException error) when (error.Failure == Failure.Definite) { oldAttemptRefused = true; }
            throw new StoreException(Failure.Definite, "publication page did not land");
        });
        var worker = new Worker("publisher", 0, wire, new ActorAdapter(store, new Probe()),
            new WorkerOptions { Monotonic = () => now - start, MaxAttempts = 2 });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        for (var step = 0; step < 8; step++) await Step(worker);
        now++;
        await store.SweepAsync();
        var repeat = await edge.SendAsync(scope, new("live"), "stalled", "ignored", null);
        check(oldAttemptRefused, "a late request cannot use a newer reservation on the same sequence after its own failure was charged");
        check(repeat is { Outcome: ActorCore.AdmissionOutcome.Duplicate, Publication.Status: ActorCore.PublicationStatus.DeadLettered } &&
              repeat.Publication.Incarnation == published.Publication!.Incarnation && store.Messages[failedKey] is { Done: true, Attempts: 2 } &&
              store.Messages.Values.Count(row => row.Message.Kind == Kinds.Event) == 1,
            "an exhausted publication keeps a dead-letter receipt and does not block an unrelated page");
        now += 20;
        await store.SweepAsync();
        check(!store.FoundationEvents.ContainsKey((scope.Tenant + "_live", "stalled")) && !store.Messages.ContainsKey(failedKey),
            "outside dead-letter retention ends at the receipt window when the keep window was shorter");
    }

    private static async Task CheckAlreadyDeliveredPage(Action<bool, string> check)
    {
        const long now = 1_702_200_030_000;
        const int count = 12;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("prior-deliveries");
        var edge = new EventIngress(store, new Requests("publisher"), "publisher");
        await edge.SendAsync(scope, new("live"), "kept", new string('x', 1_024 * 1_024), new(KeepFor: TimeSpan.FromMinutes(1)));
        for (var i = 0; i < count; i++)
            await edge.SetStartAsync(scope, "live", $"late-{i:D2}", new("event-send", "receiver"));
        var retained = store.FoundationEvents.Values.Single();
        foreach (var wait in store.Subscriptions)
            await store.AddEventAsync(new EventRoute(retained, wait).Delivery());

        var published = store.FoundationEvents.Values.Single().FoundationPublishTicket!.Value;
        var allocatedAt = 0L;
        var allocation = -1L;
        var thread = 0;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (batch.Turns is not [{ FoundationCatchUpStep: { } key }] || key != published) return;
            if (!landed)
            {
                thread = Environment.CurrentManagedThreadId;
                allocatedAt = GC.GetAllocatedBytesForCurrentThread();
            }
            else if (thread == Environment.CurrentManagedThreadId)
                allocation = GC.GetAllocatedBytesForCurrentThread() - allocatedAt;
        });
        var worker = new Worker("publisher", 0, wire, new ActorAdapter(store, new Probe()), new WorkerOptions { Monotonic = () => 0 });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        await Step(worker);
        check(allocation is >= 0 and < 1_024 * 1_024 && store.Messages[published].Done &&
            store.Messages.Values.Count(row => row.Message.Kind == Kinds.Event) == count,
            "a page advances past existing deliveries without copying their megabyte payloads");
    }

    private static async Task Step(Worker worker)
    {
        await worker.PollAsync();
        await worker.MeetAsync();
    }

    private static async Task DrainEmptyRegistrations(InMemoryStore store, int count)
    {
        var worker = new Worker("empty-registrations", 0, store, new ActorAdapter(store, new Probe()),
            new WorkerOptions { Monotonic = () => 0 });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        for (var step = 0; step < count; step++) await Step(worker);
        if (store.Messages.Values.Any(row => row.Message.ParkCatchUp is { Starts: true }))
            throw new InvalidOperationException("Expected the empty registration catch-ups to complete before publishing.");
    }

    private static async Task Pump(IScopeActivation activation)
    {
        for (var step = 0; step < 20; step++)
        {
            await activation.WokenAsync(null);
            await activation.RunAsync();
            await Task.Yield();
        }
    }

    private sealed class Probe : ActorCore.IActorType
    {
        public string Type => "event-send";
        public bool Withholds(ActorCore.ActorHeader header) => false;

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            var state = turn.State is null ? [] : Json.Read<List<string>>(turn.State);
            foreach (var message in turn.Inbox)
            {
                switch (message)
                {
                    case { Kind: ActorCore.Kinds.Start, Payload: "arm" }:
                        turn.Subscribe("live", "active");
                        break;
                    case { Kind: ActorCore.Kinds.Start, Payload: "twice" }:
                        turn.Subscribe(turn.Header.TypeData, "single");
                        turn.Subscribe(turn.Header.TypeData, "single");
                        break;
                    case { Kind: ActorCore.Kinds.Event, Payload: { } input }:
                        state.Add(input);
                        break;
                    case { Kind: "send-direct-pair", Payload: { } target }:
                        turn.Send(new(target), "direct-order", "X");
                        turn.Send(new(target), "direct-order", "Y");
                        break;
                    case { Kind: "direct-order", Payload: { } direct }:
                        state.Add(direct);
                        break;
                    case { Kind: "wait-remove" }:
                        turn.Unsubscribe(turn.Header.TypeData, "single");
                        break;
                    case { Kind: "wait-keep" }:
                        turn.Subscribe(turn.Header.TypeData, "single", keep: true);
                        turn.Subscribe(turn.Header.TypeData, "single", keep: true);
                        break;
                    case { Kind: "keep-and-send-at-cap" }:
                        turn.Subscribe(turn.Header.TypeData, message.Payload ?? "single", keep: true);
                        for (var index = 0; index < FoundationMetadataLimits.MaxTurnSends; index++)
                            turn.Send(turn.Header.Ref, "batch-at-cap", dueAt: turn.Now + 60_000);
                        break;
                    case { Kind: "wait-end" }:
                        turn.End(ActorCore.ActorStatus.Finished);
                        break;
                    case { Kind: "wait-park" }:
                        turn.Subscribe("must-not-commit", "single");
                        throw new InvalidOperationException("subscription Park witness");
                }
            }
            turn.State = Json.Write(state);
            return default;
        }

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => new((object?)null);
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }
}
