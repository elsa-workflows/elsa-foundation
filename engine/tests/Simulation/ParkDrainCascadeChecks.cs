using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Simulation;

internal static class ParkDrainCascadeChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        await Run(parentTerminate: true, check);
        await Run(parentTerminate: false, check);
        await Run(parentTerminate: true, check, expiry: true);
        await TerminatePark(parentTerminate: false, check);
        await TerminatePark(parentTerminate: true, check);
        await TerminatePark(parentTerminate: false, check, thenDelete: true);
        await TerminatePark(parentTerminate: false, check, thenDelete: true, protectAtComplete: true);
        await ExistingCascade(check);
        await RefusedTerminateDoesNotWithdraw(check, drainAlreadyOpen: false);
        await RefusedTerminateDoesNotWithdraw(check, drainAlreadyOpen: true);
        await TerminateRunningRecovery(selected: true, check);
        await TerminateRunningRecovery(selected: false, check);
        await TerminateRunningRecovery(selected: false, check, thenDelete: true);
        await TerminateAfterRecoveryComplete(check);
        await ColdRecoveryJobSuffix(check);
        foreach (var cut in Enum.GetValues<OpenCut>()) await RecoverJobAtOpen(cut, check);
    }

    private static async Task Run(bool parentTerminate, Action<bool, string> check, bool expiry = false)
    {
        const long initial = 1_702_310_020_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now) { ParkedRetentionWindow = expiry ? TimeSpan.FromMilliseconds(1) : null };
        var scope = ContractScopes.Bind("park-cascade");
        var probe = new Probe();
        var edge = new InMemoryIngress(store, new Requests("park-cascade"), "park-cascade",
            (_, kind) => kind is ActorCore.Kinds.Discard or ActorCore.Kinds.Terminate);
        var pages = new List<TurnCommit>();
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (landed) pages.AddRange(batch.Turns.Where(turn => turn.FoundationCascade is not null));
        });
        var worker = new Worker("park-cascade", 0, wire, new ActorAdapter(store, probe), new WorkerOptions { Monotonic = () => now - initial });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var parent = (await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "parent")),
            "parent", ActorCore.Kinds.Start)).Actor!.Value;
        await Step(parent);
        var child = await Spawn(parent);
        var grandchild = await Spawn(child);
        var reads = new ActorList(store, 10);
        ActorCore.Admission? stale = null;
        if (!parentTerminate)
        {
            var running = (await reads.GetAsync(scope, child))!.Selection!;
            stale = await Send(child, "old-operator", ActorCore.Kinds.Terminate, Json.Write(new ActorCore.OperatorCommand(running)),
                new(DueAt: now + 1));
        }
        await Send(child, "park", "park");
        await Step(child);
        var selection = (await reads.GetAsync(scope, child))!.Selection!;
        var payload = Json.Write(new ActorCore.OperatorCommand(selection));

        var discard = expiry ? null : await Send(child, "discard", ActorCore.Kinds.Discard, payload);
        if (parentTerminate)
        {
            await Send(parent, "end", "cancel");
            for (var step = 0; step < 3 && Row(parent).Status == InstanceStatus.Running; step++) await Step(parent);
        }
        else await Send(child, "authorized-operator", ActorCore.Kinds.Terminate, payload);
        if (expiry) now++;
        await Step(child);
        var opened = Row(child);
        var id = opened.Id;
        var source = expiry ? "parent during expiry" : parentTerminate ? "parent during discard" : "selected operator";
        check((expiry || discard?.Outcome == ActorCore.AdmissionOutcome.Accepted) && opened.ParkDiscard?.Expired == expiry &&
            opened.Children is not null && Row(grandchild).Status == InstanceStatus.Running,
            $"{source}: the drain opens before the waiting terminate and keeps its original subtree");
        if (stale is not null)
        {
            now++;
            await Step(child);
            check(stale.Outcome == ActorCore.AdmissionOutcome.Accepted && Row(child) == opened &&
                pages.All(turn => turn.Instance != id), "an operator selected before the Park gets no cascade authority at the open drain");
        }
        await Step(child);

        var refused = Row(child);
        check(refused == opened with { Revision = opened.Revision + 1, Children = null } &&
            pages.Count(turn => turn.Instance == id) == 1 &&
            pages.Where(turn => turn.Instance == id).SelectMany(turn => turn.Sent)
                .Any(message => message.CascadeOrigin && message.Target.Id == Row(grandchild).Id),
            $"{source}: the refusing commit discharges the child and preserves the open drain");
        await Step(grandchild);
        for (var step = 0; step < 4; step++) await Step(child);
        check(Row(child) is { Status: InstanceStatus.Faulted, ParkDiscarded: true, ParkDiscard: null } &&
            Row(grandchild).Status == InstanceStatus.Cancelled && pages.Count(turn => turn.Instance == id) == 1,
            $"{source}: the subtree ends and the original drain completes as Faulted");

        async Task<ActorCore.ActorRef> Spawn(ActorCore.ActorRef from)
        {
            await Send(from, "spawn-" + from.Id, "spawn");
            await Step(from);
            var result = new ActorCore.ActorRef(Row(from).State);
            await Step(result);
            return result;
        }

        ValueTask<ActorCore.Admission> Send(ActorCore.ActorRef to, string id, string kind, string? body = null,
            ActorCore.AddOptions? options = null) => edge.SendAsync(scope, new ActorCore.Target.Ref(to), id, kind, body, options);

        InstanceRow Row(ActorCore.ActorRef actor) => store.Instances[store.FoundationTarget(scope.Tenant, actor.Id)!.Id];

        async Task Step(ActorCore.ActorRef actor)
        {
            var id = store.FoundationTarget(scope.Tenant, actor.Id)!.Id;
            await worker.PollAsync();
            await worker.LoadAsync();
            await worker.FlushAsync();
            worker.RunTurn(id);
            await worker.FlushAsync();
        }
    }

    private static async Task TerminatePark(bool parentTerminate, Action<bool, string> check,
        bool thenDelete = false, bool protectAtComplete = false)
    {
        const long initial = 1_702_310_030_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now) { ParkedRetentionWindow = TimeSpan.FromMinutes(10) };
        var scope = ContractScopes.Bind("park-terminate");
        var probe = new Probe();
        var edge = new InMemoryIngress(store, new Requests("park-terminate"), "park-terminate", (_, kind) => kind is ActorCore.Kinds.Terminate or ActorCore.Kinds.Delete);
        var writes = new List<TurnCommit>();
        var refusedNotices = 0;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (landed) writes.AddRange(batch.Turns);
        }, beforeCommit: async batch =>
        {
            if (parentTerminate || batch.Turns.FirstOrDefault(turn =>
                    turn.Journal?.Contains("\"terminated\"", StringComparison.Ordinal) == true) is not { Sent: [var notice] } completion)
                return;

            var invalid = new[]
            {
                notice with { Due = long.MaxValue },
                notice with { Id = "mismatched", StorageId = notice.Id },
                notice with { Payload = Json.Write(notice.Read<FoundationChildNotice>() with { Final = false }) }
            };
            foreach (var bad in invalid)
            {
                var attempted = batch with { Turns = batch.Turns.Select(turn =>
                    ReferenceEquals(turn, completion) ? turn with { Sent = [bad] } : turn).ToArray() };
                try { await store.CommitAsync(attempted); }
                catch (StoreException error) when (error.Failure == Failure.Definite) { refusedNotices++; }
            }
        });
        Worker Owner(string node) => new(node, 0, wire, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => now - initial });
        var worker = Owner("park-terminate");
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var parent = (await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "parent")),
            "parent", ActorCore.Kinds.Start)).Actor!.Value;
        await Step(worker, parent);
        var child = await Spawn(parent);
        var descendant = await Spawn(child);
        var parentId = Row(parent).Id;
        var id = Row(child).Id;
        await Send(child, "park", "park");
        await Step(worker, child);
        var parked = Checkpoint(child);
        var expiry = store.FoundationExpiry(parked.Row)!.Armed!.Value;
        const int count = 2 * InMemoryStore.ParkPageLimit + 1;
        for (var index = 0; index < count - 1; index++)
            await Send(child, $"kept-{index}", "unexpected");
        await Step(worker, child);

        var reads = new ActorList(store, 10);
        var selection = (await reads.GetAsync(scope, child))!.Selection!;
        var payload = Json.Write(new ActorCore.OperatorCommand(selection, ThenDelete: thenDelete, ExpectedTarget: thenDelete ? child : null));
        if (parentTerminate)
        {
            await Send(parent, "end", "cancel");
            for (var step = 0; step < 3 && Row(parent).Status == InstanceStatus.Running; step++)
                await Step(worker, parent);
        }
        else
            await Send(child, "operator", ActorCore.Kinds.Terminate, payload);
        await Step(worker, child);

        var open = Row(child);
        var opened = await reads.GetAsync(scope, child);
        var openedCorrectly = open is
            { Status: InstanceStatus.Faulted, ParkDiscard: { Kind: ParkClearKind.Terminate, Cursor: null, Cleared: 0 }, Children: null } &&
            open.ParkDiscard.ThenDelete == thenDelete && opened?.Park?.OpenResolution == "terminating" && Checkpoint(child).Park == parked.Park &&
            store.MatchesFoundationSelection(scope.Tenant, child.Id, selection) &&
            Kept() == count && Notices() == 0 && !store.Messages.ContainsKey(expiry) &&
            writes.Count(turn => turn.Instance == id && turn.FoundationCascade is not null && turn.Unsubscribe) == 1;
        var source = thenDelete ? "operator ThenDelete" : parentTerminate ? "parent" : "operator";
        check(openedCorrectly, $"{source}: Terminate Open preserves the Park mark, recalls expiry and hands off the subtree without an end notice" +
            (openedCorrectly ? "" : $" (drain {open.ParkDiscard}, revision {open.Revision}, children {open.Children}, kept {Kept()}, notices {Notices()}, " +
                $"expiry still queued {store.Messages.ContainsKey(expiry)}, same Park {Checkpoint(child).Park == parked.Park})"));
        if (!openedCorrectly) return;

        await Send(child, "another", ActorCore.Kinds.Terminate, payload);
        await Send(child, "late", "unexpected");
        await Step(worker, child);
        var boundary = Row(child);
        check(boundary.ParkDiscard is { Cleared: InMemoryStore.ParkPageLimit } && Kept() == count - InMemoryStore.ParkPageLimit &&
            store.Messages.Values.Any(row => !row.Done && row.Message.Target.Id == id && row.Message.Id == "late"),
            $"{source}: the first page clears only its bounded kept prefix and withholds later arrivals");

        probe.Protect = protectAtComplete;
        await owner.DisposeAsync();
        now += 20;
        var successor = Owner("park-terminate-successor");
        await using var next = (await new DurableHost([successor]).ActivateAsync(0))!;
        for (var step = 0; step < 12; step++)
        {
            await next.WokenAsync(null);
            await next.RunAsync();
        }

        var retire = thenDelete && !protectAtComplete;
        var complete = store.ReadFoundationActor(scope.Tenant, child.Id).Actor;
        var marker = store.Instances[id];
        var ending = writes.Where(turn => turn.Instance == id && turn.Journal?.Contains("\"terminated\"", StringComparison.Ordinal) == true).ToArray();
        var ended = retire
            ? complete is null && marker is { Retired: true, Status: InstanceStatus.Cancelled } &&
                store.Journal.Values.Where(row => row.Instance == id).ToArray() is [{ Revision: -1 }]
            : complete is { Park: null, Row: { Status: InstanceStatus.Cancelled, ParkDiscard: null } } &&
                complete.EndedAt == now && complete.Row.State == parked.Row.State;
        var completedCorrectly = ended && Kept() == 0 &&
            Row(descendant).Status == InstanceStatus.Cancelled && Row(parent).Children is null && Notices() == 1 &&
            ending is [{ Sent: [var notice] }] && notice.Read<System.Text.Json.JsonElement>().GetProperty("Status").GetInt32() == (int)InstanceStatus.Cancelled &&
            store.Messages.Values.All(row => row.Message.Target.Id != id || row.Message.Kind != Kinds.Drain);
        check(completedCorrectly, $"{source}: takeover completes once as Cancelled, clears every kept key and emits the sole Cancelled notice" +
            (completedCorrectly ? "" : $" (status {marker.Status}, {marker.ParkDiscard}, {Kept()} kept, " +
                $"descendant {Row(descendant).Status}, {Notices()} final notices, {ending.Length} terminal writes, " +
                $"pending {string.Join(", ", store.Messages.Values.Where(row => !row.Done && row.Message.Target.Id == id).Select(row => $"{row.Message.Kind}/{row.Message.Id}:{row.Seen}:{row.Trial}"))})"));
        var late = store.Messages.Values.SingleOrDefault(row => row.Message.Target.Id == id && row.Message.Id == "late");
        var deliveryCommit = late is null ? -1 : writes.FindIndex(turn => turn.Consumed.Concat(turn.Done).Contains(late.Message.InboxKey));
        check(probe.UnexpectedOffers == 0 && late is { Done: true } && ending is [var finalTurn] &&
            deliveryCommit > writes.IndexOf(finalTurn),
            $"{source}: after Complete the later input is consumed without any model turn");
        if (!parentTerminate)
            check(refusedNotices == 3 && completedCorrectly,
                "the store refuses delayed, mismatched and non-final notices before the canonical Complete lands");

        int Kept() => store.Messages.Values.Count(row => row.KeptBy is not null && row.Message.Target.Id == id);
        int Notices() => writes.SelectMany(turn => turn.Sent).Count(message =>
            message.Kind == Kinds.ChildFinished && message.Sender == id && message.Target.Id == parentId &&
            message.Read<System.Text.Json.JsonElement>().GetProperty("Final").GetBoolean());

        async Task<ActorCore.ActorRef> Spawn(ActorCore.ActorRef from)
        {
            await Send(from, "spawn-" + from.Id, "spawn");
            await Step(worker, from);
            var result = new ActorCore.ActorRef(Row(from).State);
            await Step(worker, result);
            return result;
        }

        ValueTask<ActorCore.Admission> Send(ActorCore.ActorRef actor, string operation, string kind, string? body = null) =>
            edge.SendAsync(scope, new ActorCore.Target.Ref(actor), operation, kind, body);
        InMemoryStore.ActorCheckpoint Checkpoint(ActorCore.ActorRef actor) => store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!;
        InstanceRow Row(ActorCore.ActorRef actor) => Checkpoint(actor).Row;

        async Task Step(Worker node, ActorCore.ActorRef actor)
        {
            await node.PollAsync();
            await node.LoadAsync();
            await node.FlushAsync();
            node.RunTurn(store.FoundationTarget(scope.Tenant, actor.Id)!.Id);
            await node.FlushAsync();
        }
    }


    private static async Task ExistingCascade(Action<bool, string> check)
    {
        const long now = 1_702_310_040_000;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("park-terminate-cascade");
        var probe = new Probe(retainOnTerminate: true);
        const string node = "terminate-existing-cascade";
        var edge = new InMemoryIngress(store, new Requests(node), node, (_, kind) => kind == ActorCore.Kinds.Terminate);
        var landedPages = new List<TurnCommit>();
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (!landed && batch.Turns is [{ FoundationPublicationSequence: not null, FoundationCatchUpStep: not null }])
                throw new StoreException(Failure.Definite, "fixture refuses authored publication before its first insert");
            if (landed) landedPages.AddRange(batch.Turns);
        });
        var worker = new Worker(node, 0, wire, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => 0, MaxAttempts = 2 });
        await using var activation = (await new DurableHost([worker]).ActivateAsync(0))!;
        var actor = (await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "cascade-parent")),
            "start", ActorCore.Kinds.Start)).Actor!.Value;
        await Step();
        await Send("spawn", "spawn-many");
        await Step();
        check(ChildRegistry.Read(Row().Children).Count == 2_001, "existing cascade: the live actor registers 2,001 children");
        await Send("publish", "publish");
        await Step();
        await Terminate("first");
        await Step();
        check(Row() is { Status: InstanceStatus.Running, Cascade.Cursor: 1_000 },
            "existing cascade: an ordinary running Terminate leaves a legitimate unfinished cascade");
        for (var pass = 0; pass < 6 && Checkpoint().Park is null; pass++)
        {
            await worker.PollAsync();
            await worker.MeetAsync();
        }
        check(Checkpoint().Park is not null && Row() is { Status: InstanceStatus.Faulted, ParkDiscard: null, Cascade.Cursor: 1_000 },
            "existing cascade: authored publication failure Parks the exact actor while the earlier cascade remains outstanding");
        await Terminate("second");
        await Step();
        check(Row() is { Status: InstanceStatus.Faulted, ParkDiscard: null, Cascade.Cursor: 2_000 },
            "existing cascade: its previously committed second page runs before the new Terminate");
        for (var pass = 0; pass < 5 && worker.Owns && Row().ParkDiscard is null; pass++) await Step();
        var open = Row();
        check(open.ParkDiscard?.Kind == ParkClearKind.Terminate && open.Cascade?.Cursor == 2_000,
            "the selected Terminate opens an unresolved Park without replacing its existing cascade");
        for (var pass = 0; pass < 5 && Row().ParkDiscard is not null; pass++) await Step();
        var pages = landedPages.Where(turn => turn.Instance == Row().Id && turn.FoundationCascade is not null).ToArray();
        check(Row() is { Status: InstanceStatus.Cancelled, ParkDiscard: null, Cascade: null } && pages.Length == 3 &&
            pages.SelectMany(turn => turn.Sent).Where(message => message.CascadeOrigin).Select(message => message.Target.Id).Distinct().Count() == 2_001,
            "Terminate and the existing cascade complete with one command per child");

        InMemoryStore.ActorCheckpoint Checkpoint() => store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!;
        InstanceRow Row() => Checkpoint().Row;
        ValueTask<ActorCore.Admission> Send(string operation, string kind, string? payload = null) =>
            edge.SendAsync(scope, new ActorCore.Target.Ref(actor), operation, kind, payload);
        async Task Terminate(string operation)
        {
            var current = (await new ActorList(store, 10).GetAsync(scope, actor))!.Selection!;
            var accepted = await Send(operation, ActorCore.Kinds.Terminate, Json.Write(new ActorCore.OperatorCommand(current)));
            if (accepted.Outcome != ActorCore.AdmissionOutcome.Accepted)
                throw new InvalidOperationException($"Terminate is not admitted: {accepted}.");
        }
        async Task Step()
        {
            await worker.PollAsync();
            await worker.LoadAsync();
            await worker.FlushAsync();
            worker.RunTurn(RowId());
            await worker.FlushAsync();
        }
        string RowId() => store.FoundationTarget(scope.Tenant, actor.Id)!.Id;
    }

    private static async Task RefusedTerminateDoesNotWithdraw(Action<bool, string> check, bool drainAlreadyOpen)
    {
        const long initial = 1_702_310_050_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("terminate-open-recovery");
        var probe = new Probe();
        const string node = "terminate-open-recovery";
        var edge = new InMemoryIngress(store, new Requests(node), node,
            (_, kind) => kind is ActorCore.Kinds.Terminate or ActorCore.Kinds.Recover);
        var wire = new CountingStore(store, () => { });
        Worker NewWorker() => new(node, 0, wire, new ActorAdapter(store, probe), new WorkerOptions { Monotonic = () => now - initial });
        var worker = NewWorker();
        await using var oldOwner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var job = await Start("job");
        var subject = await Start("subject");
        await Step(job);
        await Step(subject);
        await Send(job, "arm-job", "arm-job");
        await Step(job);
        for (var pass = 0; pass < 10 && probe.JobTokens.Count == 0; pass++) await TurnLess();
        if (probe.JobTokens.Count != 1) throw new InvalidOperationException("The original driver failed to start.");

        if (!drainAlreadyOpen)
        {
            var running = (await new ActorList(store, 10).GetAsync(scope, subject))!.Selection!;
            var stale = await edge.SendAsync(scope, new ActorCore.Target.Ref(subject), "stale-terminate", ActorCore.Kinds.Terminate,
                Json.Write(new ActorCore.OperatorCommand(running)), new(DueAt: initial + 1));
            check(stale.Outcome == ActorCore.AdmissionOutcome.Accepted, "the stale-selection witness queues Terminate before the Park");
        }
        await Send(subject, "park", "park");
        await Step(subject);
        await Operate(subject, "open", ActorCore.Kinds.Recover);
        await Step(subject);
        check(Checkpoint(subject) is { Park: not null, Row.ParkRecovery: not null },
            "recovery trial: real Recover opens before takeover");

        if (drainAlreadyOpen)
        {
            await Operate(subject, "first-terminate", ActorCore.Kinds.Terminate);
            for (var pass = 0; pass < 5 && Checkpoint(subject).Row.ParkDiscard is null; pass++) await Step(subject);
            check(Checkpoint(subject).Row is { Status: InstanceStatus.Running, ParkDiscard.Kind: ParkClearKind.Terminate, Jobs: null, Children: null },
                "a real already-open Running Terminate has transferred all work before the recovery owner changes");
        }

        await oldOwner.DisposeAsync();
        worker = NewWorker();
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        for (var pass = 0; pass < 10 && probe.JobTokens.Count < 2; pass++) await TurnLess();
        if (probe.JobTokens.Count != 2) throw new InvalidOperationException("The new owner failed to enter an isolated job.");
        var active = probe.JobTokens[1];
        if (active.IsCancellationRequested) throw new InvalidOperationException("The isolated job started canceled.");
        now++;
        if (drainAlreadyOpen) await Operate(subject, "further-terminate", ActorCore.Kinds.Terminate);
        for (var pass = 0; pass < 6; pass++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
        }
        if (drainAlreadyOpen)
        {
            check(!active.IsCancellationRequested && probe.JobTokens.Count == 2,
                "a further selected Terminate during an existing Terminate drain leaves an unrelated trial intact");
        }
        else
            check(!active.IsCancellationRequested && Checkpoint(subject).Row.ParkRecovery is not null && probe.JobTokens.Count == 2,
                "a stale Terminate during open Recover leaves the unrelated trial driver alone");

        InMemoryStore.ActorCheckpoint Checkpoint(ActorCore.ActorRef actor) => store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!;
        ValueTask<ActorCore.Admission> Send(ActorCore.ActorRef actor, string operation, string kind, string? body = null) =>
            edge.SendAsync(scope, new ActorCore.Target.Ref(actor), operation, kind, body);
        async Task<ActorCore.ActorRef> Start(string id) =>
            (await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, id)), id, ActorCore.Kinds.Start)).Actor!.Value;
        async Task Operate(ActorCore.ActorRef actor, string id, string kind)
        {
            var selection = (await new ActorList(store, 10).GetAsync(scope, actor))!.Selection!;
            var response = await Send(actor, id, kind, Json.Write(new ActorCore.OperatorCommand(selection)));
            if (response.Outcome != ActorCore.AdmissionOutcome.Accepted) throw new InvalidOperationException($"{kind} refused.");
        }
        async Task TurnLess()
        {
            await worker.PollAsync();
            await worker.LoadAsync();
            await worker.FlushAsync();
        }
        async Task Step(ActorCore.ActorRef actor)
        {
            await TurnLess();
            worker.RunTurn(store.FoundationTarget(scope.Tenant, actor.Id)!.Id);
            await worker.FlushAsync();
        }
    }

    private static async Task TerminateRunningRecovery(bool selected, Action<bool, string> check, bool thenDelete = false)
    {
        const long initial = 1_702_310_060_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("terminate-running-recover");
        var probe = new Probe(restoreTrial: true);
        var scheduler = new HeldScheduler();
        var queuedAtOpen = 0;
        var requests = new Requests("terminate-recover");
        var edge = new InMemoryIngress(store, requests, "terminate-recover",
            (_, kind) => kind is ActorCore.Kinds.Recover or ActorCore.Kinds.Terminate or ActorCore.Kinds.Delete);
        var writes = new List<TurnCommit>();
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (landed) writes.AddRange(batch.Turns);
            else if (batch.Turns.Any(turn => turn.Row is { Status: InstanceStatus.Running, ParkDiscard.Kind: ParkClearKind.Terminate } &&
                turn.Journal is not null))
            {
                queuedAtOpen = scheduler.Count;
                scheduler.RunAll();
            }
        });
        Worker Owner(string name) => new(name, 0, wire, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => now - initial, JobScheduler = scheduler, Transport = new JobOpenReplies(requests) });
        var worker = Owner("recover-first");
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var parent = (await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "parent")), "parent", ActorCore.Kinds.Start)).Actor!.Value;
        await Step(parent);
        await Send(parent, "spawn", "spawn");
        await Step(parent);
        var child = new ActorCore.ActorRef(Row(parent).State);
        await Step(child);
        await Send(child, "arm", "arm-job");
        await Step(child);
        await Send(child, "park", "park");
        await Step(child);
        var id = Row(child).Id;
        for (var index = 0; index <= 2 * InMemoryStore.ParkPageLimit; index++)
            await Send(child, $"input-{index}", "unexpected", index == 0 ? new string('x', 5 * 1_024 * 1_024) : null);
        await Step(child);
        var reads = new ActorList(store, 10);
        var parked = (await reads.GetAsync(scope, child))!.Selection!;
        var selection = Json.Write(new ActorCore.OperatorCommand(parked));
        if (!selected)
            check(await Send(child, "ambiguous", ActorCore.Kinds.Terminate) is
                { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.StaleSelection },
                "an unselected operator cannot terminate the parked actor before Recover opens");
        await Send(child, "recover", ActorCore.Kinds.Recover, selection);
        var queuedDelete = selected ? edge.RequestAsync(scope, new ActorCore.Target.Ref(child), "queued-delete", ActorCore.Kinds.Delete,
            selection, null, new ActorCore.RequestOptions(null, now + 1_000)).AsTask() : null;
        await Step(child);
        if (queuedDelete is not null)
        {
            var before = Row(child);
            await Step(child);
            var refusal = await queuedDelete.WaitAsync(TimeSpan.FromSeconds(5));
            check(before is { Status: InstanceStatus.Running, ParkRecovery: not null } && Row(child) == before &&
                  refusal is { Error: "stale selection" },
                "DT-5 a Delete admitted during the Park loses its authority when Recover clears the terminal mark");
            await NoTerminalMark("fresh-recover-delete", before);
        }
        await Step(child);
        var recovering = Row(child);
        var source = selected ? "selected" : "unselected";
        var prepared = recovering is { Status: InstanceStatus.Running, ParkRecovery: { Restored: 1 } } &&
            store.Messages.Values.Any(row => row.Message.Target.Id == id && row.ReleasedBy is not null);
        check(prepared, $"{source}: the running Recover has already restored a large input and a kept suffix remains");
        if (!prepared) return;

        var termination = thenDelete
            ? Json.Write(new ActorCore.OperatorCommand(null, ThenDelete: true, ExpectedTarget: child))
            : selected ? selection : null;
        var admission = await Send(child, "terminate", ActorCore.Kinds.Terminate, termination);
        for (var pass = 0; pass < 4 && Row(child).ParkDiscard is null; pass++) await Step(child);
        var opened = Row(child);
        var openedView = await reads.GetAsync(scope, child);
        var open = opened is { Status: InstanceStatus.Running, ParkRecovery: null, ParkDiscard.Kind: ParkClearKind.Terminate } &&
            opened.ParkDiscard!.ThenDelete == thenDelete &&
            opened.ParkResolutionGeneration == recovering.ParkResolutionGeneration + 1 &&
            store.Messages.Values.All(row => row.Message.Target.Id != id || row.Message.Kind != Kinds.Drain ||
                row.Message.InboxKey == opened.ParkDiscard!.Control) &&
            openedView is { Header.EndedAt: null, Park.OpenResolution: "terminating" } && writes.Any(turn =>
                turn.Instance == id && turn.Journal == InMemoryStore.InterruptedRecoverJournal(recovering.ParkRecovery));
        check(admission.Outcome == ActorCore.AdmissionOutcome.Accepted && open,
            $"{source}: Terminate recalls the last Recover control, journals the interruption and opens a new generation without an end mark");
        if (!open) return;
        if (selected) await NoTerminalMark("fresh-terminate-delete", opened);
        var pendingJobs = store.Messages.Values.Count(row => row.Message.Target.Id == id && row.Message.Kind == Kinds.Job &&
            (!row.Done || row.KeptBy is not null));
        var stoodDown = queuedAtOpen > 0 && probe.JobTokens.Count == 0 && opened.Jobs is null && pendingJobs == 0;
        check(stoodDown, $"{source}: a queued callback cannot enter during the opening commit and the cascade settles its ticket" +
            (stoodDown ? "" : $" (queued {queuedAtOpen}, entries {probe.JobTokens.Count}, jobs {opened.Jobs}, tickets {pendingJobs})"));

        var priorOffers = probe.UnexpectedOffers;
        await Send(child, "late", "unexpected");
        await Step(child);
        var cleared = Row(child) is { Status: InstanceStatus.Running, ParkDiscard.Cleared: InMemoryStore.ParkPageLimit } &&
            store.Messages.Values.Any(row => row.Message.Target.Id == id && !row.Done && row.Message.Id == "late");
        check(cleared,
            $"{source}: the first Terminate page clears kept inputs and withholds the late input");
        if (!cleared) return;
        await owner.DisposeAsync();
        now++;
        var successor = Owner("recover-successor");
        await using var active = (await new DurableHost([successor]).ActivateAsync(0))!;
        for (var pass = 0; pass < 15; pass++)
        {
            await active.WokenAsync(null);
            await active.RunAsync();
        }
        var terminal = await reads.GetAsync(scope, child);
        var marker = store.Instances[id];
        var acceptedEnd = thenDelete ? terminal is null && marker.Retired &&
            store.Journal.Values.Where(row => row.Instance == id).ToArray() is [{ Revision: -1 }]
            : terminal is { Park: null, Header.EndedAt: var ended } && ended == now;
        check(marker is { Status: InstanceStatus.Cancelled, ParkRecovery: null, ParkDiscard: null } &&
            Row(parent).Children is null && acceptedEnd && probe.UnexpectedOffers == priorOffers &&
            writes.SelectMany(turn => turn.Sent).Count(message => message.Kind == Kinds.ChildFinished &&
                message.Sender == id && message.Read<FoundationChildNotice>() is { Final: true, Status: InstanceStatus.Cancelled }) == 1 &&
            store.Messages.Values.All(row => row.Message.Target.Id != id || row.KeptBy is null && row.Done),
            $"{source}: takeover clears the suffix, the parent sees one Cancelled end, and no restored or late input reaches the model");
        if (!selected && !thenDelete)
            check(await Send(child, "terminate", ActorCore.Kinds.Terminate) is { Outcome: ActorCore.AdmissionOutcome.Duplicate },
                "the accepted unselected Terminate remains a duplicate after the drain ends");

        if (selected)
        {
            var cancelled = (await reads.GetAsync(scope, child))?.Selection;
            if (cancelled is null)
            {
                check(false, "DT-5 Complete must seal the new Cancelled mark");
                return;
            }
            var delete = await Send(child, "qualified-after-complete", ActorCore.Kinds.Delete, Json.Write(new ActorCore.OperatorCommand(cancelled)));
            for (var pass = 0; pass < 8 && !store.Instances[id].Retired; pass++)
            {
                await active.WokenAsync(null);
                await active.RunAsync();
            }
            check(delete.Outcome == ActorCore.AdmissionOutcome.Accepted && store.Instances[id].Retired,
                "DT-5 the new Cancelled mark qualifies Delete after the former Running drain completes");
        }

        async Task NoTerminalMark(string operation, InstanceRow before)
        {
            var messages = store.Messages.Count;
            var rejected = await Send(child, operation, ActorCore.Kinds.Delete, selection);
            check(rejected is { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.StaleSelection } &&
                  store.Messages.Count == messages && Row(child) == before,
                $"DT-5 {operation} cannot use the retained Park identity as a terminal mark");
        }

        InstanceRow Row(ActorCore.ActorRef actor) => store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!.Row;
        ValueTask<ActorCore.Admission> Send(ActorCore.ActorRef actor, string operation, string kind, string? payload = null) =>
            edge.SendAsync(scope, new ActorCore.Target.Ref(actor), operation, kind, payload);

        async Task Step(ActorCore.ActorRef actor)
        {
            await worker.PollAsync();
            await worker.LoadAsync();
            await worker.FlushAsync();
            worker.RunTurn(store.FoundationTarget(scope.Tenant, actor.Id)!.Id);
            await worker.FlushAsync();
        }
    }

    private static async Task TerminateAfterRecoveryComplete(Action<bool, string> check)
    {
        const long initial = 1_702_310_061_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var probe = new Probe(restoreTrial: true, restoreSubscription: true);
        var scope = ContractScopes.Bind("terminate-after-recover");
        var scheduler = new HeldScheduler();
        var requests = new Requests("terminate-after-recover");
        var edge = new InMemoryIngress(store, requests, "terminate-after-recover",
            (_, kind) => kind is ActorCore.Kinds.Recover or ActorCore.Kinds.Terminate);
        var worker = new Worker("terminate-after-recover", 0, store, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => now - initial, JobScheduler = scheduler, Transport = new JobOpenReplies(requests) });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var parent = (await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "parent")), "parent", ActorCore.Kinds.Start)).Actor!.Value;
        await Step(parent);
        var child = await Spawn(parent);
        var descendant = await Spawn(child);
        await Send(child, "arm", "arm-job");
        await Step(child);
        await Send(child, "park", "park");
        await Step(child);
        var parked = Checkpoint(child);
        var read = (await new ActorList(store, 8).GetAsync(scope, child))!;
        var due = now + 1_000;
        var request = requests.OpenBound("deferred-terminate", due + 1_000, scope.Tenant, null);
        var queued = store.AdmitFoundationOperator(scope.Tenant, child.Id, null, "deferred-terminate", Kinds.Terminate,
            null, due, null, read.Selection, request.ReplyAddress("terminate-after-recover"));
        await Send(child, "recover", ActorCore.Kinds.Recover, Json.Write(new ActorCore.OperatorCommand(read.Selection)));
        for (var pass = 0; pass < 12 && Checkpoint(child).Park is not null; pass++)
        {
            now += 11;
            await Step(child);
        }
        await Step(parent);
        var recovered = Checkpoint(child);
        var parentRow = Checkpoint(parent).Row;
        var descendantRow = Checkpoint(descendant).Row;
        var wait = store.Subscriptions.SingleOrDefault(row => row.Instance == recovered.Row.Id);
        var generation = JobRegistry.Generation(recovered.Row, "trial");
        var job = generation is { } current
            ? InboxKey.Ticket(recovered.Row.Id, "trial", recovered.Row.Creation, current) : default;
        var staged = queued.Outcome == InMemoryStore.OperatorAdmission.Accepted && parked.Park is not null &&
            recovered is { Park: null, Terminal: null, Row: { Status: InstanceStatus.Running, ParkRecovery: null, Children: not null } } &&
            wait is not null && generation is not null && store.Messages.GetValueOrDefault(job) is { Done: false } &&
            descendantRow.Status == InstanceStatus.Running && request.Answer is null;
        check(staged, "P-8 the delayed selected Terminate still waits after Complete restores the running actor's registry");
        if (!staged) return;

        var journal = store.Journal.Values.ToArray();
        now = due;
        await Step(child);
        await Step(parent);
        check(request.Answer is CreationResult { Result: "StaleSelection" } && Checkpoint(child) == recovered &&
            Checkpoint(parent).Row == parentRow && Checkpoint(descendant).Row == descendantRow &&
            store.Messages.ContainsKey(job) && store.Subscriptions.Contains(wait!) && store.Journal.Values.SequenceEqual(journal),
            $"P-8 the old Park selection leaves the recovered actor, job, subscription and subtree unchanged " +
            $"(reply {request.Answer}; actor {Checkpoint(child) == recovered}; parent {Checkpoint(parent).Row == parentRow})");

        var ordinary = await Send(child, "plain-terminate", ActorCore.Kinds.Terminate);
        await Step(child);
        await Step(descendant);
        await Step(parent);
        check(ordinary.Outcome == ActorCore.AdmissionOutcome.Accepted && Checkpoint(child).Row.Status == InstanceStatus.Cancelled &&
            Checkpoint(descendant).Row.Status == InstanceStatus.Cancelled && Checkpoint(parent).Row.Children is null &&
            !store.Messages.ContainsKey(job) && !store.Subscriptions.Contains(wait!),
            "P-8 an unselected Terminate still cancels the recovered run and its subtree");

        InMemoryStore.ActorCheckpoint Checkpoint(ActorCore.ActorRef actor) => store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!;
        ValueTask<ActorCore.Admission> Send(ActorCore.ActorRef actor, string id, string kind, string? body = null) =>
            edge.SendAsync(scope, new ActorCore.Target.Ref(actor), id, kind, body);
        async Task<ActorCore.ActorRef> Spawn(ActorCore.ActorRef actor)
        {
            await Send(actor, "spawn-" + actor.Id, "spawn");
            await Step(actor);
            var childActor = new ActorCore.ActorRef(Checkpoint(actor).Row.State);
            await Step(childActor);
            return childActor;
        }

        async Task Step(ActorCore.ActorRef actor)
        {
            await Prime(worker);
            worker.RunTurn(store.FoundationTarget(scope.Tenant, actor.Id)!.Id);
            await worker.FlushAsync();
        }
    }

    private static async Task ColdRecoveryJobSuffix(Action<bool, string> check)
    {
        const long initial = 1_702_310_073_000;
        var now = initial;
        var count = CascadeProtocol.PageLimit + 1;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("cold-job-suffix");
        var probe = new Probe(restoreMany: true);
        var scheduler = new HeldScheduler();
        var edge = new InMemoryIngress(store, new Requests("cold-job-suffix"), "cold-job-suffix",
            (_, kind) => kind is ActorCore.Kinds.Recover or ActorCore.Kinds.Terminate);
        InboxKey? suffix = null;
        var observed = false;
        var pendingAtPage = false;
        var settledByPage = false;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            if (suffix is not { } key || !batch.Turns.Any(turn => turn.FoundationCascade is { Input: not null })) return;
            if (!landed) pendingAtPage = store.Messages.GetValueOrDefault(key) is { Done: false };
            else settledByPage = !store.Messages.ContainsKey(key);
        });
        var birth = await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "ready")), "start", ActorCore.Kinds.Start);
        var target = new ActorCore.Target.Ref(birth.Actor!.Value);
        var address = store.FoundationTarget(scope.Tenant, target.Actor.Id)!.Id;
        var first = Owner("first", 2_048);
        await using var active = (await new DurableHost([first]).ActivateAsync(0))!;
        await Step(first);
        await Send("arm-many", "arm-many");
        await Step(first);
        await Send("park", "park");
        await Step(first);
        var selection = (await new ActorList(store, 10).GetAsync(scope, target.Actor))!.Selection!;
        await Send("resume", ActorCore.Kinds.Recover, Json.Write(new ActorCore.OperatorCommand(selection, ActorCore.RecoverMode.RetryAll)));
        for (var pass = 0; pass < 4 && store.Instances[address].ParkRecovery is null; pass++) await Step(first);
        var running = store.Instances[address] is { Status: InstanceStatus.Running, ParkRecovery: not null } &&
            JobRegistry.Read(store.Instances[address].Jobs).Count == count;
        check(running && probe.JobTokens.Count == 0, "WJ-1 the live Recover registers 1,001 jobs before Terminate");
        if (!running) return;

        await Send("terminate", ActorCore.Kinds.Terminate, Json.Write(new ActorCore.OperatorCommand(selection)));
        for (var pass = 0; pass < 4 && store.Instances[address].ParkDiscard is null; pass++) await Step(first);
        var jobs = store.Messages.Where(pair => pair.Value.Message.Kind == Kinds.Job && !pair.Value.Done).ToArray();
        var paged = store.Instances[address] is { ParkDiscard.Kind: ParkClearKind.Terminate, Cascade.Cursor: CascadeProtocol.PageLimit } &&
            jobs is [var remaining] && remaining.Value.Message.Read<JobTicket>().Key == "trial-1000";
        check(paged, "WJ-1 Open clears the first 1,000 tickets and keeps the last for page two");
        if (!paged) return;
        suffix = jobs[0].Key;
        await active.DisposeAsync();
        scheduler.RunAll();

        now++;
        var cold = Owner("cold", 1);
        await using var successor = (await new DurableHost([cold]).ActivateAsync(0))!;
        for (var pass = 0; pass < 32 && !observed; pass++) await Prime(cold);
        scheduler.RunAll();
        var observedBeforePage = observed && store.Messages.GetValueOrDefault(suffix.Value) is { Done: false } && probe.JobTokens.Count == 0;
        for (var pass = 0; pass < 32 && store.Instances[address].Status == InstanceStatus.Running; pass++) await Step(cold);
        check(observedBeforePage && pendingAtPage && settledByPage && probe.JobTokens.Count == 0 &&
            store.Instances[address] is { Status: InstanceStatus.Cancelled, Cascade: null, ParkDiscard: null },
            "WJ-1 a cold owner reads the last pending job without entering its body and page two settles it");

        Worker Owner(string node, int pollLimit) => new(node, 0, wire, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => now - initial, JobScheduler = scheduler, PollLimit = pollLimit,
                OnObservedDelivery = delivery => observed |= suffix is { } key && delivery.Message.InboxKey == key });
        ValueTask<ActorCore.Admission> Send(string operation, string kind, string? payload = null) =>
            edge.SendAsync(scope, target, operation, kind, payload);
        async Task Step(Worker worker)
        {
            await Prime(worker);
            worker.RunTurn(address);
            await worker.FlushAsync();
        }
    }

    private enum OpenCut { NoTerminate, Acknowledgement, Refused, Entered, ParentRefused }

    private static async Task RecoverJobAtOpen(OpenCut cut, Action<bool, string> check)
    {
        const long initial = 1_702_310_075_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("recovered-job-open");
        var probe = new Probe(restoreTrial: true);
        var scheduler = new HeldScheduler();
        var requests = new Requests("recovered-job-open");
        var edge = new InMemoryIngress(store, requests, "recovered-job-open",
            (_, kind) => kind is ActorCore.Kinds.Recover or ActorCore.Kinds.Terminate);
        var reads = new ActorList(store, 10);
        var refused = 0;
        var queuedAtBoundary = 0;
        var entriesAtBoundary = 0;
        var aliveAtLand = false;
        InstanceRow? beforeOpen = null;
        var wire = new CountingStore(store, () => { }, (batch, landed) =>
        {
            var opening = batch.Turns.FirstOrDefault(turn => turn.Row is { Status: InstanceStatus.Running, ParkDiscard.Kind: ParkClearKind.Terminate });
            if (opening is null) return;
            if (!landed) beforeOpen ??= store.Instances[opening.Instance];
            if (landed && cut == OpenCut.Entered)
                aliveAtLand = probe.JobTokens is [var token] && !token.IsCancellationRequested;
            if ((landed && cut == OpenCut.Acknowledgement) || (!landed && cut == OpenCut.Refused))
            {
                queuedAtBoundary += scheduler.Count;
                scheduler.RunAll();
                entriesAtBoundary = probe.JobTokens.Count;
            }
            if (landed || cut is not (OpenCut.Refused or OpenCut.ParentRefused) || refused >= 2) return;
            refused++;
            throw new StoreException(Failure.Definite, "The fixture refuses Open before any write.");
        });

        var born = await edge.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "ready")), "start", ActorCore.Kinds.Start);
        var target = new ActorCore.Target.Ref(born.Actor!.Value);
        var address = store.FoundationTarget(scope.Tenant, target.Actor.Id)!.Id;
        var parent = target;
        var parentAddress = address;
        var first = Owner("first");
        await using var original = await Activate(first);
        await Step(first);
        if (cut == OpenCut.ParentRefused)
        {
            await Send("spawn", "spawn");
            await Step(first);
            target = new ActorCore.Target.Ref(new(Row().State));
            address = store.FoundationTarget(scope.Tenant, target.Actor.Id)!.Id;
            await Step(first);
        }
        await Send("arm", "arm-job");
        await Step(first);
        var ticket = store.Messages.Values.Single(row => row.Message.Kind == Kinds.Job);
        await original.DisposeAsync();
        scheduler.RunAll();

        var trial = Owner("trial");
        await using var trialOwner = await Activate(trial);
        for (var pass = 0; pass < 15 && ticket.Trial != trial.Fences.Single().Epoch; pass++) await Prime(trial);
        var onTrial = ticket.Trial != 0 && ticket.Trial == trial.Fences.Single().Epoch;
        check(onTrial && probe.JobTokens.Count == 0, $"WJ-1 {cut} establishes a durable trial before body entry");
        if (!onTrial) return;

        now += (long)Defaults.Lease.TotalMilliseconds + 1;
        var owner = Owner("successor");
        await using var active = await Activate(owner);
        for (var pass = 0; pass < 15 && Row().Status != InstanceStatus.Faulted; pass++) await Step(owner);
        if (Row().Status != InstanceStatus.Faulted)
        {
            check(false, $"WJ-1 {cut} parks the exhausted physical job");
            return;
        }
        for (var index = 0; index <= 2 * InMemoryStore.ParkPageLimit; index++)
            await Send($"pending-{index}", "unexpected", index == 0 ? new string('x', 5 * 1024 * 1024) : null);
        await Step(owner);
        var park = (await reads.GetAsync(scope, target.Actor))!.Selection!;
        await Send("recover", ActorCore.Kinds.Recover, Json.Write(new ActorCore.OperatorCommand(park, ActorCore.RecoverMode.RetryAll)));
        scheduler.RunAll();
        await Step(owner);
        await Step(owner);
        for (var pass = 0; pass < 4; pass++) await Prime(owner);
        var recovering = Row();
        var release = new ParkRelease(recovering.Creation, recovering.ParkResolutionGeneration);
        var pending = store.Messages.Values.SingleOrDefault(row => row.Message.Kind == Kinds.Job && !row.Done);
        var ready = recovering is { Status: InstanceStatus.Running, ParkRecovery: not null } && pending?.ReleasedBy == release &&
            scheduler.Count == 1 && probe.JobTokens.Count == 0;
        check(ready, $"WJ-1 {cut} queues a restored job while Recover has a kept suffix");
        if (!ready) return;

        if (cut is OpenCut.NoTerminate or OpenCut.Entered) scheduler.RunAll();
        if (cut == OpenCut.NoTerminate)
        {
            check(probe.JobTokens is [var token] && !token.IsCancellationRequested,
                "WJ-1 the same restored callback enters while Recover runs without Terminate");
            return;
        }

        if (cut == OpenCut.ParentRefused)
        {
            var command = await edge.SendAsync(scope, parent, "end-parent", ActorCore.Kinds.Terminate);
            for (var pass = 0; pass < 8 && store.Instances[parentAddress].Status == InstanceStatus.Running; pass++)
            {
                await Prime(owner);
                owner.RunTurn(parentAddress);
                await owner.FlushAsync();
            }
            var parentEnded = command.Outcome == ActorCore.AdmissionOutcome.Accepted &&
                store.Instances[parentAddress].Status == InstanceStatus.Cancelled;
            check(parentEnded, "WJ-1 the real parent completes a cancellation with a child cascade");
            if (!parentEnded) return;
            for (var pass = 0; pass < 4 && refused == 0; pass++) await Step(owner);
            var stillQueued = store.Messages.Values.SingleOrDefault(row => row.Message.Target.Id == address &&
                row.Message.Kind == Kinds.Terminate && row.Message.CascadeOrigin && !row.Done);
            check(refused == 2 && !owner.Owns && Row() == beforeOpen && stillQueued is not null,
                "WJ-1 a refused parent Open leaves the committed Recover and exact cascade command pending" +
                $" (refused {refused}, owned {owner.Owns}, pending {stillQueued is not null}, recovery {Row().ParkRecovery is not null})");
            now += (long)Defaults.Lease.TotalMilliseconds + 1;
            var retry = Owner("parent-retry");
            await using var next = await Activate(retry);
            for (var pass = 0; pass < 12 && Row().ParkDiscard is null; pass++) await Step(retry);
            check(Row() is { ParkDiscard.Kind: ParkClearKind.Terminate, ParkRecovery: null } &&
                stillQueued is not null && !store.Messages.ContainsKey(stillQueued.Message.InboxKey) && probe.JobTokens.Count == 0,
                "WJ-1 the next owner applies the pending parent command without entering the restored job" +
                $" ({Row().Status}, drain {Row().ParkDiscard?.Kind}, entries {probe.JobTokens.Count})");
            return;
        }

        var terminate = Json.Write(new ActorCore.OperatorCommand(park));
        var reply = cut == OpenCut.Refused
            ? edge.RequestAsync(scope, target, "terminate", ActorCore.Kinds.Terminate, terminate, null,
                new ActorCore.RequestOptions(null, now + 1_000)).AsTask()
            : null;
        var admission = reply is null ? await Send("terminate", ActorCore.Kinds.Terminate, terminate) : null;
        for (var pass = 0; pass < 4 && Row().ParkDiscard is null && refused == 0; pass++) await Step(owner);
        var after = Row();
        var landed = admission?.Outcome == ActorCore.AdmissionOutcome.Accepted &&
            after is { Status: InstanceStatus.Running, ParkDiscard.Kind: ParkClearKind.Terminate, ParkRecovery: null };
        switch (cut)
        {
            case OpenCut.Acknowledgement:
                check(landed && queuedAtBoundary == 1 && entriesAtBoundary == 0,
                    "WJ-1 a queued callback cannot enter after Open lands while acknowledgement is held" + $" ({landed}, queued {queuedAtBoundary}, entered {entriesAtBoundary})");
                break;
            case OpenCut.Refused:
                var response = await reply!.WaitAsync(TimeSpan.FromSeconds(5));
                check(response.Error == "resolution unavailable",
                    "WJ-1 the refused operator request receives resolution unavailable after the refusal lands");
                check(refused == 2 && queuedAtBoundary == 1 && entriesAtBoundary == 0 && after == beforeOpen &&
                      owner.Owns && beforeOpen?.ParkRecovery is { } prior && store.Messages.ContainsKey(prior.Control) &&
                      store.Messages.Values.Any(row => ReferenceEquals(row, pending) && !row.Done),
                    "WJ-1 the refused Open preserves the exact Recover row, control and pending ticket" + $" (refused {refused}, {after.Status}, owns {owner.Owns})");
                for (var pass = 0; pass < 5 && probe.JobTokens.Count == 0; pass++)
                {
                    await Prime(owner);
                    scheduler.RunAll();
                }
                check(probe.JobTokens is [var retried] && !retried.IsCancellationRequested && Row() == beforeOpen,
                    "WJ-1 refusing Open releases the restriction and the restored job can enter");
                break;
            case OpenCut.Entered:
                check(landed && aliveAtLand && probe.JobTokens is [var entered] && entered.IsCancellationRequested,
                    "WJ-1 applying the first cascade page cancels the original entered driver's token" + $" ({landed}, live {aliveAtLand}, entries {probe.JobTokens.Count})");
                break;
        }

        Worker Owner(string node) => new(node, 0, wire, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => now - initial, JobScheduler = scheduler, MaxAttempts = 1, Transport = new JobOpenReplies(requests) });
        async Task<IScopeActivation> Activate(Worker worker) => (await new DurableHost([worker]).ActivateAsync(0))!;
        InstanceRow Row() => store.ReadFoundationActor(scope.Tenant, target.Actor.Id).Actor!.Row;
        ValueTask<ActorCore.Admission> Send(string operation, string kind, string? payload = null) =>
            edge.SendAsync(scope, target, operation, kind, payload);

        async Task Step(Worker worker)
        {
            await Prime(worker);
            worker.RunTurn(address);
            await worker.FlushAsync();
        }
    }

    private static async Task Prime(Worker worker)
    {
        await worker.PollAsync();
        await worker.LoadAsync();
        await worker.FlushAsync();
    }

    private sealed class JobOpenReplies(Requests requests) : IReplyTransport
    {
        public void Send(string node, Reply reply) => requests.Receive(reply);
    }

    private sealed class Probe(bool retainOnTerminate = false, bool restoreTrial = false, bool restoreMany = false,
        bool restoreSubscription = false) : ActorCore.IActorType
    {
        public string Type => "park-cascade";
        public int UnexpectedOffers { get; private set; }
        public List<CancellationToken> JobTokens { get; } = [];

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var message in turn.Inbox)
                switch (message.Kind)
                {
                    case "spawn-many":
                        for (var child = 0; child < 2_001; child++) turn.Start(new(Type, "leaf"));
                        break;
                    case "publish": turn.Publish("cascade-topic", "witness", TimeSpan.FromMinutes(1)); break;
                    case "arm-job":
                        turn.StartJob("trial");
                        if (restoreSubscription) turn.Subscribe("ready", "waiting");
                        break;
                    case "arm-many":
                        foreach (var job in ManyJobs()) turn.StartJob(job.Key);
                        break;
                    case "spawn": turn.State = turn.Start(new(Type, "child")).Id; break;
                    case "park": throw new InvalidOperationException("The fixture parks the parent.");
                    case "unexpected": UnexpectedOffers++; break;
                    case ActorCore.Kinds.Terminate when retainOnTerminate && turn.Header.TypeData == "cascade-parent": break;
                    case "cancel":
                    case ActorCore.Kinds.Terminate: turn.End(ActorCore.ActorStatus.Cancelled); break;
                }
            return default;
        }

        public async ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken)
        {
            JobTokens.Add(cancellationToken);
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        internal bool Protect { get; set; }
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => Protect;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) =>
            new([], restoreMany ? ManyJobs() : restoreTrial ? [new("trial", null)] : [],
                restoreSubscription ? [new("ready", "waiting", false)] : []);

        private static ActorCore.JobSpec[] ManyJobs() => Enumerable.Range(0, CascadeProtocol.PageLimit + 1)
            .Select(index => new ActorCore.JobSpec($"trial-{index:D4}", null)).ToArray();
    }
}
