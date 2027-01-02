using System.Runtime.CompilerServices;
using Elsa.Actors.Admissions;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

/// <summary>Exercises the real owner with host-provided actor material for a finish, a subscription and a short timer.</summary>
public static class InlineMemoryChecks
{
    public const int StartContentBytes = FoundationMetadataLimits.StartContentBytes;

    public static async Task<int> RunAsync<T>(ActorCore.IActorType actor, ContributionRule[] supported,
        T pure, T waiting, T shortWait, Func<T, ActorCore.StartSpec> start, Func<T, object> capture,
        Func<StartSpec, object, bool> matchesMaterial, Func<object> otherMaterial, Func<string> maximumInput,
        StringWriter trace, CancellationToken token)
    {
        long now = 10_000;
        var store = new InMemoryStore(2, () => now);
        var options = new WorkerOptions { Monotonic = () => now, Partitions = 2, MaxBatch = 2 };
        var key = new byte[32];
        var self = new FoundationSelfIssuer(seed => FoundationSelfSend.Handle(key, seed));
        var ordinary = new Worker("ordinary", 0, store, new ActorAdapter(new InlineHeaders(), actor,
            supported: supported), options);
        await ordinary.TakeAsync(token);
        var excluded = Creator(pure);
        Check(TryQueue(ordinary, excluded, capture(pure)) is null,
            "a default qualified owner refuses local Ephemeral starts");
        await ordinary.ReleaseAsync(token);

        var owner = Worker.ForNode("inline", store, new ActorAdapter(new InlineHeaders(matchesMaterial), actor, self,
            supported: supported), options);
        await owner.GainSetAsync([0, 1], token);
        var fresh = Creator(pure);
        Check(TryQueue(owner, fresh, new object()) is null &&
            TryQueue(owner, fresh, capture(waiting)) is null &&
            TryQueue(owner, fresh, otherMaterial()) is null &&
            owner.QueuedInlineRootCount == 0 && trace.ToString().Length == 0 && store.Instances.Count == 0,
            "invalid material is refused before queueing, registry fallback, or Park");
        var completed = Queue(owner, fresh, pure);
        Check(!completed.IsCompleted, "queue acknowledgement does not claim a committed start");
        Check(TryQueue(owner, fresh, capture(pure)) is null,
            "an exact pending creator cannot be queued twice");
        Check(await SettleAsync(owner, completed) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished),
            "the selected first turn reports a write-free end");
        Check(store.Instances.Count == 0 && store.Messages.Count == 0 && store.Journal.Count == 0 &&
            store.FoundationTarget("ephemeral-fixture", fresh.FoundationRootBinding!.Value.Reference) is null,
            "a write-free run leaves no actor identity, inbox, checkpoint or journal");
        Check(trace.ToString().Contains("selected body", StringComparison.Ordinal) &&
            !trace.ToString().Contains("wrong registry body", StringComparison.Ordinal),
            "the admitted local material wins over the registry");

        var delayed = Creator(shortWait);
        var shortReceipt = Queue(owner, delayed, shortWait);
        while (!owner.Unwritten.Contains(delayed.Target.Id) && !shortReceipt.IsCompleted)
        {
            token.ThrowIfCancellationRequested();
            await owner.RunAsync(token);
        }
        Check(!shortReceipt.IsCompleted && store.Instances.Count == 0 && store.Messages.Count == 0,
            "a one-way short timer waits in memory without completing its receipt");
        now += 100;
        Check(await SettleAsync(owner, shortReceipt) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished) &&
            store.Instances.Count == 0 && store.Messages.Count == 0 && store.Journal.Count == 0,
            "the authenticated short timer continues and ends without storage");

        var yielding = Creator(waiting);
        Check(await SettleAsync(owner, Queue(owner, yielding, waiting)) == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running),
            "a subscription reports a durable continuation only after its first commit");
        var exact = yielding.FoundationRootBinding!.Value.Reference;
        Check(store.FoundationTarget("ephemeral-fixture", exact)?.Id == yielding.Target.Id &&
            store.FoundationTarget("other-tenant", exact) is null &&
            store.Instances[yielding.Target.Id].Status == InstanceStatus.Running &&
            store.Subscriptions.SingleOrDefault() is { } wait && wait.Instance == yielding.Target.Id &&
            wait.Tenant == "ephemeral-fixture" &&
            trace.ToString().Split("waiting once", StringSplitOptions.None).Length == 2,
            "promotion retains the original actor, tenant, subscription and completed work");

        var lost = Queue(owner, Creator(pure, partition: 1), pure);
        var retained = Queue(owner, Creator(pure), pure);
        Check(owner.QueuedInlineRootCount == options.MaxBatch &&
            TryQueue(owner, Creator(pure), capture(pure)) is null,
            "the pending inline batch caps all queued captures");
        await owner.LoseAsync([1], rebalancing: true, token);
        Check(!owner.Holds(1) && store.Partitions[1].Owner is null && await lost.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost) &&
            !retained.IsCompleted && owner.QueuedInlineRootCount == 1,
            "partial handoff drops that partition's queued capture and receipt");
        Check(await owner.GainAsync(1, token), "the same owner can regain the released partition");
        var gained = Queue(owner, Creator(pure, partition: 1), pure);
        Check(owner.QueuedInlineRootCount == options.MaxBatch &&
            await SettleAsync(owner, retained) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished) &&
            await SettleAsync(owner, gained) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished),
            "retained and regained partitions can fill and drain the bounded batch");

        var shutdown = Queue(owner, Creator(pure), pure);
        await owner.ReleaseAsync(token);
        Check(await shutdown.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
            "shutdown settles a queued start whose owner was lost");

        await using var bounded = Worker.ForNode("bounded-inline", store, new ActorAdapter(new InlineHeaders(matchesMaterial), actor, self,
            supported: supported),
            options with { MaxBatch = 4 });
        await bounded.GainSetAsync([0, 1], token);
        // Retain a full-sized creator without making its waiting actor state large as well.
        var largeWaiting = Creator(shortWait, input: Creator(shortWait).Payload!.PadRight(FoundationMetadataLimits.StartContentBytes));
        var waitingReceipt = Queue(bounded, largeWaiting, shortWait);
        while (!bounded.Unwritten.Contains(largeWaiting.Target.Id) && !waitingReceipt.IsCompleted)
        {
            token.ThrowIfCancellationRequested();
            await bounded.RunAsync(token);
        }
        Check(bounded.Unwritten.Contains(largeWaiting.Target.Id) && !waitingReceipt.IsCompleted,
            "the maximum-sized creator is retained through a short in-memory wait");
        var discarded = Queue(bounded, Creator(pure, partition: 1, input: maximumInput()), pure);
        var replacement = Creator(pure, input: maximumInput());
        Check(bounded.QueuedInlineRootCount == 1 &&
            TryQueue(bounded, replacement, capture(pure)) is null,
            "a maximum legal input fits, but three such captures do not fit while one waits outside the queue");
        await bounded.LoseAsync([1], token);
        Check(!bounded.Holds(1) && store.Partitions[1].Owner is null && await discarded.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
            "handover settles the queued maximum input without giving it a turn");
        var replacementReceipt = Queue(bounded, replacement, pure);
        now += 100;
        Check(await SettleAsync(bounded, replacementReceipt) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished) &&
            await SettleAsync(bounded, waitingReceipt) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished),
            "handover releases exactly the discarded bytes, and the retained short wait can still finish");

        Check(await bounded.GainAsync(1, token), "both placement partitions are now held");
        var pressure = RootAdmissionPressure.CreateDefault();
        var leftName = ForPartition("left", 0);
        var rightName = ForPartition("right", 1);
        var approved = Creator(pure).Start! with { Creation = null };
        Check(bounded.TryPlaceQualifiedInlineStart(0, "changed-input", approved, capture(pure), null,
                pressure, target => Creator(pure, input: "{}", address: target)) is null &&
            bounded.QueuedInlineRootCount == 0,
            "placement cannot swap the input after the exact creator spec is validated");
        var left = Place(leftName, pure);
        var right = Place(rightName, pure);
        Check(left.Creator.Target.Partition == 0 && right.Creator.Target.Partition == 1 &&
            await SettleAsync(bounded, left.Receipt) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished) &&
            await SettleAsync(bounded, right.Receipt) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished),
            "the stable actor-name placement spreads over both healthy owned partitions");

        var handingOver = Place(ForPartition("handover", 1), shortWait, largeWaiting.Payload);
        while (!bounded.Unwritten.Contains(handingOver.Creator.Target.Id) && !handingOver.Receipt.IsCompleted)
        {
            token.ThrowIfCancellationRequested();
            await bounded.RunAsync(token);
        }
        (Message Creator, Task<InlineRootResult> Receipt)? duringHandover = null;
        store.Locking = _ =>
        {
            store.Locking = null;
            Check(bounded.Holds(1), "handover is committing the old partition's memory before dropping the fence");
            duringHandover = Place(ForPartition("prefer-leaving", 1), pure);
        };
        await bounded.LoseAsync([1], token);
        Check(!bounded.Holds(1) && store.Partitions[1].Owner is null && await handingOver.Receipt.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
            duringHandover is { Creator.Target.Partition: 0 } available &&
            await SettleAsync(bounded, available.Receipt) == new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished),
            "a start whose preferred fence is still held but handing over queues on the remaining fence");

        var resetFirst = Queue(bounded, Creator(pure, input: maximumInput()), pure);
        var resetSecond = Queue(bounded, Creator(pure, input: maximumInput()), pure);
        Check(bounded.QueuedInlineRootCount == 2, "promotion frees the held maximum-sized capture");
        await bounded.ReleaseAsync(token);
        Check(await resetFirst.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost) &&
            await resetSecond.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost) &&
            await bounded.GainAsync(0, token) &&
            await SettleAsync(bounded, Queue(bounded, Creator(pure, input: maximumInput()), pure)) ==
                new InlineRootResult(InlineRootDisposition.WriteFree, InstanceStatus.Finished),
            "reset clears all capture reservations before reacquisition");

        var dormant = QueueDormantRoot();
        Check(await SettleAsync(bounded, dormant.Receipt) == new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running) &&
            store.Subscriptions.Any(subscription => subscription.Instance == dormant.Actor) && bounded.InboxCountOf(dormant.Actor) == 0,
            "the promoted actor is dormant with its committed wait still active");
        GC.Collect();
        Check(!dormant.Input.TryGetTarget(out _), "the dormant actor does not retain its original creator body after promotion");
        await bounded.ReleaseAsync(token);
        await CheckDurableHandoffAsync();
        await CheckRemoteTimerAsync();
        return 0;

        async Task CheckDurableHandoffAsync()
        {
            var issuer = new object();
            var gate = new TrialGate();
            using var interrupted = CancellationTokenSource.CreateLinkedTokenSource(token);
            var headers = new InlineHeaders(matchesMaterial, issuer);
            var host = DurableHost.ForNode("handoff", store, new ActorAdapter(headers, actor, self, supported: supported),
                options.Partitions, options with { Gate = gate, AfterAnswerConsumed = interrupted.Cancel });
            var run = ((IScopeHost)host).AttachRuntime()!;
            var worker = host.NodeWorker!;
            var kept = await ActivateAsync(0);
            var departing = await ActivateAsync(1);

            var trial = new Delivery(Creator(pure), 1);
            if (!gate.TryBegin(ordinary, [trial])) throw new InvalidOperationException("The other worker could not begin its trial.");
            var taken = QueueDurable(1);
            await host.RunNodeAsync(token);
            Check(worker.QueuedInlineRootCount == 0 && !taken.IsCompleted,
                "a peer's trial leaves the start pending after dequeue");
            await departing.DisposeAsync();
            gate.Finished(ordinary, trial);
            Check(await taken.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
                "handoff cannot offer a dequeued start to durable admission");

            departing = await ActivateAsync(1);
            var retained = QueueDurable(0);
            var unstarted = QueueDurable(1);
            ReportOnly(1);
            await departing.DisposeAsync();
            Check(await unstarted.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.Refused) &&
                !retained.IsCompleted && worker.QueuedInlineRootCount == 1,
                "partial handoff refuses only the departing durable start even when a heartbeat omits its sibling");

            departing = await ActivateAsync(1);
            var lost = QueueDurable(1);
            ReportOnly(0);
            await departing.DisposeAsync();
            Check(worker.WaitingAnswerSentAt is not null && worker.Holds(0) && !worker.Holds(1) &&
                await lost.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
                "a pending heartbeat loss takes precedence over planned handoff without consuming the answer");

            departing = await ActivateAsync(1);
            var canceled = QueueDurable(1);
            ReportOnly(0);
            try
            {
                await host.RunNodeAsync(interrupted.Token);
                throw new InvalidOperationException("The heartbeat loss was not interrupted.");
            }
            catch (OperationCanceledException) when (interrupted.IsCancellationRequested && !token.IsCancellationRequested) { }
            Check(!worker.AnswerWaiting && worker.Holds(1) && !canceled.IsCompleted,
                "canceling the pass leaves the loss consumed and the start queued");
            await departing.DisposeAsync();
            Check(await canceled.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
                "a heartbeat loss survives an interrupted pass before handoff");

            departing = await ActivateAsync(1);
            var request = new Request("held", now + 1000) { Tenant = "ephemeral-fixture" };
            var held = QueueDurable(1, new(request.Tenant, "handoff", request, false, null));
            await departing.DisposeAsync();
            Check(await held.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
                "a request waiting for a reply cannot fall back to one-way admission");

            await ActivateAsync(1);
            var draining = QueueDurable(1);
            ReportOnly(0);
            await worker.DrainEnteredTurnsAsync(token);
            Check(worker.Holds(0) && !worker.Holds(1) && !retained.IsCompleted &&
                await draining.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
                "a heartbeat during shutdown reports ownership loss without opening durable admission");

            departing = await ActivateAsync(1);
            var stopping = QueueDurable(1);
            await run.PrepareToStopAsync(token);
            await departing.DisposeAsync();
            Check(await stopping.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost) &&
                !retained.IsCompleted, "a partial release during shutdown cannot open durable admission");
            await kept.DisposeAsync();
            run.Stopped();
            Check(await retained.WaitAsync(token) == new InlineRootResult(InlineRootDisposition.OwnershipLost),
                "the last release settles the retained durable start as lost");

            async Task<IScopeActivation> ActivateAsync(int partition) =>
                await host.ActivateAsync(partition, token) ?? throw new InvalidOperationException("The host could not activate the partition.");

            void ReportOnly(int partition) => worker.HeartbeatAnswered(worker.BeforeHeartbeat(),
                new([new(partition, worker.EpochOf(partition))], now, new(1, [], now)));

            Task<InlineRootResult> QueueDurable(int partition, HeldRootRequest? caller = null)
            {
                var creator = Creator(pure, partition);
                var operation = caller is null ? InlineStartRules.OneWayOperationDigest(creator.Id) : FoundationRootCreator.OperationDigest(creator.Id);
                var message = creator with { ReplyTo = caller?.Address, Start = creator.Start! with { InlineCommitOperation = operation } };
                return TryQueue(worker, message, capture(pure), issuer, caller)
                    ?? throw new InvalidOperationException("The host could not queue the durable creator.");
            }
        }

        async Task CheckRemoteTimerAsync()
        {
            long ticks = 0;
            var timer = Creator(shortWait);
            var prepared = Creator(waiting);
            var queued = Creator(waiting);
            var remote = new CountingStore(store, () => { }) { FoundationClock = null };
            await using var worker = Worker.ForNode("remote", remote, new ActorAdapter(new InlineHeaders(matchesMaterial),
                actor, self, supported: supported), options with { Monotonic = () => ticks, ShortWait = TimeSpan.Zero });
            await worker.GainSetAsync([0], token);
            var running = new InlineRootResult(InlineRootDisposition.Committed, InstanceStatus.Running);
            Check(await SettleAsync(worker, Queue(worker, timer, shortWait)) == running,
                "the timer commits before the other starts arrive");
            var due = store.Messages.Values.Single(row => row.Message.Target == timer.Target).Message.Due!.Value;
            var firstRevision = store.Instances[timer.Target.Id].Revision;

            // The worker crosses one more millisecond boundary than the store before the next poll.
            ticks += due - now;
            now = due - 1;
            Check(worker.Now == now, "the owner counts only whole elapsed milliseconds between store readings");
            await worker.WokenAsync(null, token);
            Task<InlineRootResult>? queuedReceipt = null;
            store.Locking = _ =>
            {
                store.Locking = null;
                queuedReceipt = Queue(worker, queued, waiting);
            };
            var result = await SettleAsync(worker, Queue(worker, prepared, waiting));
            Check(result == running && queuedReceipt is not null && await SettleAsync(worker, queuedReceipt) == running &&
                store.Instances[prepared.Target.Id].Status == InstanceStatus.Running &&
                store.Instances[queued.Target.Id].Status == InstanceStatus.Running,
                "both the prepared start and the start queued during its commit are durable");
            Check(store.Instances[timer.Target.Id].Revision == firstRevision,
                "the prefetched timer stays pending one millisecond before its deadline");

            now = due;
            await worker.WokenAsync(null, token);
            await worker.RunAsync(token);
            Check(worker.Now == due && store.Instances[timer.Target.Id].Status == InstanceStatus.Finished,
                "a fresh store reading admits the due timer without another worker tick");
            ticks++;
            await worker.RunAsync(token);
            Check(store.Instances[timer.Target.Id].Revision == firstRevision + 1,
                "the timer commits exactly once across the clock boundary");
        }

        static string ForPartition(string name, int partition) => InstanceRef.Spread(name, 2) == partition ? name : name + "1";

        [MethodImpl(MethodImplOptions.NoInlining)]
        (string Actor, Task<InlineRootResult> Receipt, WeakReference<string> Input) QueueDormantRoot()
        {
            var input = Creator(waiting).Payload!.PadRight(FoundationMetadataLimits.StartContentBytes);
            var creator = Creator(waiting, input: input);
            return (creator.Target.Id, Queue(bounded, creator, waiting), new WeakReference<string>(input));
        }

        (Message Creator, Task<InlineRootResult> Receipt) Place(string name, T selected, string? input = null)
        {
            var material = capture(selected);
            var spec = Creator(selected, input: input).Start! with { Creation = null };
            return bounded.TryPlaceQualifiedInlineStart(0, name, spec, material, null, pressure,
                target => Creator(selected, input: spec.Input, address: target)) ??
                throw new InvalidOperationException("The owner could not place a qualified creator.");
        }

        Message Creator(T selected, int partition = 0, string? input = null, InstanceRef? address = null)
        {
            const string tenant = "ephemeral-fixture";
            var spec = start(selected);
            string operation;
            do operation = Guid.NewGuid().ToString("N");
            while (InstanceRef.Spread(tenant + "_" + operation, 2) != partition);
            var target = address ?? InstanceRef.In(partition, tenant + "_" + operation);
            var reference = store.ReferenceFor(tenant, new(target.Id, 1));
            return FoundationRootCreator.Create(target, operation, FoundationRootCreator.OperationDigest(operation),
                new StartSpec(spec.Type, spec.TypeData, input ?? spec.Input, Ephemeral: spec.Ephemeral), null, null)
                with { FoundationRootBinding = (target.Id, tenant, reference) };
        }

        async Task<InlineRootResult> SettleAsync(Worker worker, Task<InlineRootResult> completion)
        {
            while (!completion.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                await worker.RunAsync(token);
                if (!completion.IsCompleted) await Task.Delay(5, token);
            }
            return await completion;
        }
        Task<InlineRootResult> Queue(Worker owner, Message creator, T material) =>
            TryQueue(owner, creator, capture(material))
            ?? throw new InvalidOperationException("The test owner could not queue its qualified creator.");
        // The name chooses among the partitions the owner holds, so the creator must already be addressed to that one.
        Task<InlineRootResult>? TryQueue(Worker owner, Message creator, object material, object? issuer = null, HeldRootRequest? held = null) =>
            owner.TryPlaceQualifiedInlineStart(0, NameOf(creator.Target), creator.Start! with { Creation = null }, material, issuer, null, target =>
                target == creator.Target ? creator : throw new InvalidOperationException($"The owner placed the start at {target.Id}, not at {creator.Target.Id}."), held)?.Receipt;
        static string NameOf(InstanceRef target) => target.Id[(target.Id.IndexOf('/') + 1)..];
    }

    private sealed record InlineHeaders(Func<StartSpec, object, bool>? ValidateInlineMaterial = null, object? InlineIssuer = null) : IRootDispatchHeaders
    {
        public (string Tenant, string Reference) Creator(Message creator) => creator.FoundationRootBinding is { } binding
            ? (binding.Tenant, binding.Reference) : throw new InvalidOperationException("Missing qualified creator.");
        public FoundationDispatchHeader Checkpoint(InstanceRow row) =>
            row.FoundationDispatchHeader ?? throw new InvalidOperationException("Missing qualified checkpoint header.");
    }

    private static void Check(bool result, string description)
    {
        if (!result) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
