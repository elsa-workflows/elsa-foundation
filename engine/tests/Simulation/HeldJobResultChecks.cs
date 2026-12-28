using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Simulation;

internal static class HeldJobResultChecks
{
    private const string JobKey = "run";

    public static async Task Run(Action<bool, string> check, Flaw flaws)
    {
        foreach (var inline in new[] { false, true })
            foreach (var shape in new[] { "outside-release", "self-release", "poll-one", "singleton", "singleton-cancel", "send-cap" })
                await Schedule(inline, shape, flaws, (ok, name) => check(ok, $"{(inline ? "inline first write" : "durable")}, {shape}: {name}"));
        foreach (var shape in new[] { "cut-same-owner", "cut-takeover" })
            await Schedule(false, shape, flaws, (ok, name) => check(ok, $"{shape}: {name}"));
        await CancelSettledTicket(terminate: false, check);
        await CancelSettledTicket(terminate: true, check);
        await CancelPendingTicket(check);
        await ReplacePendingTicket(check);
        await DropJobStartedThisTurn(check);
        await ReadLegacyResult(registered: true, check);
        await ReadLegacyResult(registered: false, check);
    }

    private static async Task CancelSettledTicket(bool terminate, Action<bool, string> check)
    {
        const long now = 1_701_300_100_000;
        var store = new InMemoryStore(1, () => now);
        var probe = new Probe("settled");
        var scope = ContractScopes.Bind("settled-job");
        Worker Owner(string node) => new(node, 0, store, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => 0 });
        var first = Owner("settled-first");
        var ingress = new InMemoryIngress(store, new Requests(first.Node), first.Node, (_, _) => true);
        await using var active = (await new DurableHost([first]).ActivateAsync(0))!;
        var start = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "ready", null)), "start", ActorCore.Kinds.Start);
        var target = new ActorCore.Target.Ref(start.Actor!.Value);
        await Pump(active);

        var row = store.Instances.Values.Single();
        var ticket = InboxKey.Ticket(row.Id, JobKey, row.Creation);
        var fence = first.Fences.Single();
        // The fixture represents an already-settled ticket that a retained registry still names.
        var settle = new TurnCommit(row.Id, null, null, [ticket], [], [], [], [], null);
        var settled = await store.CommitAsync(new(fence.Partition, fence.Epoch, fence.Position, Defaults.Lease,
            false, [settle], [], []));
        var ready = settled.Landed && !store.Messages.ContainsKey(ticket) && store.Instances[row.Id].Jobs is not null;
        var label = terminate ? "terminal cancel" : "ordinary cancel";
        check(ready, $"{label}: the exact registry still names the job after its ticket settles");
        if (!ready) return;

        await active.DisposeAsync();
        var next = Owner("settled-take");
        await using var successor = (await new DurableHost([next]).ActivateAsync(0))!;
        var view = (await new ActorList(store, 10).GetAsync(scope, target.Actor))!;
        var sent = await ingress.SendAsync(scope, target, "cancel", terminate ? ActorCore.Kinds.Terminate : "cancel",
            terminate ? Json.Write(new ActorCore.OperatorCommand(view.Selection!)) : null);
        await Pump(successor);
        var updated = store.Instances[row.Id];
        check(sent.Outcome == ActorCore.AdmissionOutcome.Accepted && updated.Jobs is null &&
            updated.Status == (terminate ? InstanceStatus.Cancelled : InstanceStatus.Running) &&
            (terminate || updated.State == "cancelled job") && probe.Entries == 1 && probe.Applied == 0 &&
            store.Ghost.Count == 0,
            $"{label}: the next owner removes the registry entry and commits with no counted delete of a missing ticket");
    }

    private static async Task CancelPendingTicket(Action<bool, string> check)
    {
        const long now = 1_701_300_200_000;
        var store = new InMemoryStore(1, () => now);
        var probe = new Probe("pending-cancel");
        var scope = ContractScopes.Bind("pending-job");
        var worker = new Worker("pending-owner", 0, store, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => 0 });
        var ingress = new InMemoryIngress(store, new Requests(worker.Node), worker.Node);
        await using var active = (await new DurableHost([worker]).ActivateAsync(0))!;
        var start = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "ready", null)), "start", ActorCore.Kinds.Start);
        var target = new ActorCore.Target.Ref(start.Actor!.Value);
        await Pump(active);
        var row = store.Instances.Values.Single();
        var ticket = InboxKey.Ticket(row.Id, JobKey, row.Creation);
        var stored = store.Messages[ticket].Message.Read<JobTicket>();
        var armed = stored.Timer is { } timer && store.Messages.ContainsKey(InboxKey.Issued(timer)) && probe.Entries == 1;
        check(armed, "the pending cancel fixture has a running job and an armed deadline");
        if (!armed) return;

        await ingress.SendAsync(scope, target, "cancel", "cancel");
        await Pump(active);
        probe.Release.TrySetResult();
        await Pump(active);
        check(store.Instances[row.Id] is { State: "cancelled job", Jobs: null, Status: InstanceStatus.Running } &&
            !store.Messages.ContainsKey(ticket) && !store.Messages.ContainsKey(InboxKey.Issued(stored.Timer!)) &&
            !store.Messages.ContainsKey(InboxKey.JobResult(row.Id, JobKey, row.Creation)) && probe.Entries == 1 && probe.Applied == 0,
            "cancelling a pending job counts its present ticket and deadline, then drops its late result");
    }

    // #6923: a job cancelled in the turn that started it was never sent, and gives back the generation it took. A root
    // writer accepts a generation only with the job that took it.
    private static async Task DropJobStartedThisTurn(Action<bool, string> check)
    {
        const long now = 1_701_300_225_000;
        var store = new InMemoryStore(1, () => now);
        var probe = new Probe("start-cancel");
        var scope = ContractScopes.Bind("start-cancel");
        var worker = new Worker("start-cancel-owner", 0, store, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => 0 });
        var ingress = new InMemoryIngress(store, new Requests(worker.Node), worker.Node);
        await using var active = (await new DurableHost([worker]).ActivateAsync(0))!;
        var start = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "ready", null)), "start", ActorCore.Kinds.Start);
        var target = new ActorCore.Target.Ref(start.Actor!.Value);
        await Pump(active);
        var row = store.Instances.Values.Single();
        bool Pending(string kind) => store.Messages.Values.Any(delivery => delivery is { Done: false } && delivery.Message.Kind == kind);
        check(row is { State: "dropped job", Status: InstanceStatus.Running, Jobs: null, NextJobGeneration: 0 } &&
            !Pending(Kinds.Job) && !Pending(Kinds.JobDeadline),
            "a job cancelled in the turn that started it leaves no ticket or deadline and gives back its generation");

        await ingress.SendAsync(scope, target, "fresh-job", "fresh-job");
        await Pump(active);
        var fresh = store.Instances[row.Id];
        check(fresh is { NextJobGeneration: 1 } && JobRegistry.Generation(fresh, JobKey) == 0 &&
            store.Messages.ContainsKey(InboxKey.Ticket(row.Id, JobKey, row.Creation)),
            "the next job takes the generation the dropped job gave back");

        // Two jobs started in one turn and cancelled in the order they started, as a root's end cancels them, give back
        // both generations.
        await ingress.SendAsync(scope, target, "cancel", "cancel");
        await Pump(active);
        var before = store.Instances[row.Id].NextJobGeneration;
        await ingress.SendAsync(scope, target, "start-two-cancel", "start-two-cancel");
        await Pump(active);
        var after = store.Instances[row.Id];
        check(before == 1 && after is { State: "dropped two", Jobs: null, NextJobGeneration: 1 } && !Pending(Kinds.Job),
            "two jobs cancelled in the order they started in their turn give back both generations");
    }

    private static async Task ReplacePendingTicket(Action<bool, string> check)
    {
        const long now = 1_701_300_250_000;
        var store = new InMemoryStore(1, () => now);
        var probe = new Probe("replace-pending");
        var scope = ContractScopes.Bind("replace-pending");
        Worker Owner(string node) => new(node, 0, store, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => 0 });
        var worker = Owner("replacement-owner");
        var ingress = new InMemoryIngress(store, new Requests(worker.Node), worker.Node);
        await using var active = (await new DurableHost([worker]).ActivateAsync(0))!;
        var start = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "ready", null)), "start", ActorCore.Kinds.Start);
        var target = new ActorCore.Target.Ref(start.Actor!.Value);
        await Pump(active);
        var row = store.Instances.Values.Single();
        var previous = InboxKey.Ticket(row.Id, JobKey, row.Creation);
        var original = store.Messages.GetValueOrDefault(previous);
        var armed = original is { Done: false } && JobRegistry.Generation(row, JobKey) == 0 && probe.Entries == 1;
        check(armed, "the first pending job uses the existing generation-zero address");
        if (!armed) return;

        await ingress.SendAsync(scope, target, "replace-job", "replace-job");
        await Pump(active);
        var checkpoint = store.Instances[row.Id];
        var pending = store.Messages.Values.Where(delivery => delivery is { Done: false, Message.Kind: Kinds.Job }).ToArray();
        var current = InboxKey.Ticket(row.Id, JobKey, row.Creation, 1);
        var replaced = checkpoint is { State: "replaced job", Status: InstanceStatus.Running, NextJobGeneration: 2 } &&
            JobRegistry.Generation(checkpoint, JobKey) == 1 && !store.Messages.ContainsKey(previous) && pending is [var replacement] &&
            replacement.Message.InboxKey == current && current.Id == previous.Id + "#g1" && probe.Entries == 2 && store.Ghost.Count == 0;
        check(replaced, "a single fenced turn cancels the old ticket and establishes its same-key replacement under a distinct generation");
        if (!replaced) return;

        await active.DisposeAsync();
        // Insert obsolete rows below the worker to separate routing from callback cancellation.
        var oldTicket = original!.Message;
        var oldResult = oldTicket with
        {
            Id = oldTicket.Id + "/result", Kind = Kinds.JobFinished, FoundationJobResult = true, FoundationHeldJobResult = true,
            Payload = Json.Write(new JobFinished(JobKey, Json.Write("obsolete"), null))
        };
        store.Messages.Add(oldResult.InboxKey, new(oldResult, original.Seq, 0) { Held = true });
        var successor = Owner("replacement-successor");
        await using var next = (await new DurableHost([successor]).ActivateAsync(0))!;
        await Pump(next);
        check(!store.Messages.ContainsKey(oldResult.InboxKey) && probe.Applied == 0 &&
            JobRegistry.Generation(store.Instances[row.Id], JobKey) == 1,
            "a lone obsolete held result is discarded without waiting for a stimulus");

        store.Messages.Add(previous, new(oldTicket, original.Seq, 0));
        await Pump(next);
        check(!store.Messages.ContainsKey(previous) && !store.Messages.ContainsKey(oldResult.InboxKey) &&
            store.Messages.ContainsKey(current) && JobRegistry.Generation(store.Instances[row.Id], JobKey) == 1 &&
            probe.Entries == 3 && probe.Applied == 0 && probe.Offers.All(offer => !offer.Contains(Kinds.JobFinished, StringComparison.Ordinal)),
            "a successor drops obsolete tickets and results without entering or changing the current job");

        var driver = successor.JobCompletion(row.Id, JobKey, row.Creation);
        check(driver is not null && successor.JobCompletion(row.Id, JobKey) is null &&
            successor.JobCompletion(row.Id, JobKey, row.Creation + 1) is null,
            "the successor finds the current attempt only for the requested creation");
        if (driver is null) return;
        probe.Release.TrySetResult();
        await driver.WaitAsync(TimeSpan.FromSeconds(5));
        check(!successor.JobResultReady(row.Id, JobKey) && !successor.JobResultReady(row.Id, JobKey, row.Creation + 1) &&
            successor.JobResultReady(row.Id, JobKey, row.Creation),
            "a buffered result is visible only for the requested creation");
        successor.RunTurn(row.Id);
        await successor.FlushAsync();
        var result = InboxKey.JobResult(row.Id, JobKey, row.Creation, 1);
        check(!store.Messages.ContainsKey(current) &&
            store.Messages.GetValueOrDefault(result) is { Done: false, Message: { FoundationJobResult: true, JobGeneration: 1 } } &&
            JobRegistry.Generation(store.Instances[row.Id], JobKey) == 1 && probe.Applied == 0,
            "a timed job materializes only the current generation's authenticated result before actor delivery");
        await Pump(next);
        check(store.Instances[row.Id] is { State: "replacement", Jobs: null, NextJobGeneration: 2 } &&
            !store.Messages.ContainsKey(current) && probe.Applied == 1,
            "the current generation applies its own result exactly once and clears its registry entry");

        await ingress.SendAsync(scope, target, "fresh-job", "fresh-job");
        await Pump(next);
        check(JobRegistry.Generation(store.Instances[row.Id], JobKey) == 2 &&
            store.Messages.ContainsKey(InboxKey.Ticket(row.Id, JobKey, row.Creation, 2)),
            "a new start keeps advancing the counter even after the registry is empty");
        check(current != InboxKey.Ticket(row.Id, JobKey + "#g1", row.Creation) &&
            current != InboxKey.Ticket(row.Id, JobKey, row.Creation + 1, 1) &&
            InboxKey.JobResult(row.Id, JobKey, row.Creation, 1).Id == current.Id + "/result",
            "the length prefix separates suffix-like keys, creations and result addresses");

        var checkpointWithCounter = store.Instances[row.Id];
        var rewind = new TurnCommit(row.Id,
            checkpointWithCounter with { NextJobGeneration = 1, Revision = checkpointWithCounter.Revision + 1 },
            checkpointWithCounter.Revision, [], [], [], [], [], null);
        var fence = successor.Fences.Single();
        var refused = false;
        try { await store.CommitAsync(new(fence.Partition, fence.Epoch, fence.Position, Defaults.Lease, false, [rewind], [], [])); }
        catch (StoreException error) when (error.Failure == Failure.Definite) { refused = true; }
        check(refused && store.Instances[row.Id] == checkpointWithCounter,
            "a fenced write cannot rewind the counter while the creation is still live");
    }

    private static async Task ReadLegacyResult(bool registered, Action<bool, string> check)
    {
        const long now = 1_701_300_275_000;
        var store = new InMemoryStore(1, () => now);
        var probe = new Probe("legacy-result");
        var scope = ContractScopes.Bind("legacy-result");
        Worker Owner(string node) => new(node, 0, store, new ActorAdapter(store, probe),
            new WorkerOptions { Monotonic = () => 0 });
        var first = Owner("legacy-result-first");
        var ingress = new InMemoryIngress(store, new Requests(first.Node), first.Node);
        await using var active = (await new DurableHost([first]).ActivateAsync(0))!;
        await ingress.SendAsync(scope, new ActorCore.Target.Start(new(probe.Type, "ready", null)), "start", ActorCore.Kinds.Start);
        await Pump(active);
        var row = store.Instances.Values.Single();
        var key = InboxKey.Ticket(row.Id, JobKey, row.Creation);
        var initial = store.Messages[key];
        await active.DisposeAsync();

        // Restore the pre-counter Foundation representation with a recorded generation-zero completion.
        var legacy = row with { NextJobGeneration = null, Jobs = registered ? Json.Write(new[] { JobKey }) : null };
        var result = initial.Message with
        {
            Id = initial.Message.Id + "/result", Kind = Kinds.JobFinished, FoundationJobResult = true,
            Payload = Json.Write(new JobFinished(JobKey, Json.Write("legacy value"), null))
        };
        store.Instances[row.Id] = legacy;
        store.Messages.Remove(key);
        store.Messages.Add(result.InboxKey, new(result, initial.Seq, 0));

        var nextOwner = Owner("legacy-result-take");
        await using var next = (await new DurableHost([nextOwner]).ActivateAsync(0))!;
        await Pump(next);
        var updated = store.Instances[row.Id];
        check(!store.Messages.ContainsKey(result.InboxKey) && updated.Jobs is null && probe.Entries == 1 &&
            (registered ? probe.Applied == 1 && updated.State == "legacy value" : probe.Applied == 0 && updated == legacy),
            registered ? "a pre-counter result with a matching legacy registry applies once"
                : "a pre-counter result without a matching legacy registry is discarded before actor delivery");
        if (!registered)
        {
            store.Messages.Add(key, new(initial.Message, initial.Seq, 0));
            await Pump(next);
            check(!store.Messages.ContainsKey(key) && store.Instances[row.Id] == legacy && probe.Entries == 1,
                "a pre-counter ticket without a matching Foundation registry is discarded before driver entry");
        }
    }

    private static async Task Schedule(bool inline, string shape, Flaw flaws, Action<bool, string> check)
    {
        const long initial = 1_701_300_000_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var actor = new Probe(shape);
        var scope = ContractScopes.Bind("held-result");
        var requests = new Requests("first-owner");
        Worker WorkerFor(string node) => new(node, 0, store, new ActorAdapter(store, actor),
            new WorkerOptions { Monotonic = () => now - initial, PollLimit = shape == "poll-one" ? 1 : 500, Flaws = flaws });
        var worker = WorkerFor("first-owner");
        ActorCore.IIngress edge = new InMemoryIngress(store, requests, "first-owner", (selected, _) => selected == scope, inlineOwner: worker);
        var start = new ActorCore.Target.Start(new(actor.Type, "ready", null, Ephemeral: inline));
        using var http = new CancellationTokenSource();
        var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var request = inline ? edge.RequestAsync(scope, start, "start", ActorCore.Kinds.Start, null, null,
            new(null, now + 10_000, Inline: true), http.Token).AsTask() : null;
        try
        {
            var started = await edge.SendAsync(scope, start, "start", ActorCore.Kinds.Start);
            await Pump(owner);
            var target = new ActorCore.Target.Ref(started.Actor!.Value);
            var header = store.FoundationTarget(scope.Tenant, target.Actor.Id);
            check(actor.Entries == 1 && (header is null) == inline,
                "the original attempt enters with the expected checkpoint mode");

            var local = worker.Instances.Single().Row!;
            var driver = worker.JobCompletion(local.Id, JobKey, local.Creation)!;
            actor.Release.SetResult();
            await driver.WaitAsync(TimeSpan.FromSeconds(5));
            worker.RunTurn(local.Id);
            var withCut = shape.StartsWith("cut-", StringComparison.Ordinal);
            if (withCut)
            {
                await actor.EnteredHold.Task.WaitAsync(TimeSpan.FromSeconds(5));
                now++;
                var release = await edge.SendAsync(scope, target, "release", "release");
                var view = await new ActorList(store, 10).GetAsync(scope, target.Actor);
                now++;
                var terminate = await edge.SendAsync(scope, target, "terminate", ActorCore.Kinds.Terminate,
                    Json.Write(new ActorCore.OperatorCommand(view!.Selection!)));
                check(release.Outcome == ActorCore.AdmissionOutcome.Accepted && terminate.Outcome == ActorCore.AdmissionOutcome.Accepted,
                    "release and terminate are admitted during the paused Hold turn");
                actor.FinishHold.SetResult();
            }
            await worker.FlushAsync();

            var row = store.Instances.Values.Single();
            var ticket = InboxKey.Ticket(row.Id, JobKey, row.Creation);
            var result = InboxKey.JobResult(row.Id, JobKey, row.Creation);
            if (shape == "send-cap")
            {
                check(row.Status == InstanceStatus.Faulted && row.Fault?.Contains("10,000", StringComparison.Ordinal) == true &&
                    !store.Messages.Values.Any(delivery => delivery.Message.Kind == "overflow") && !store.Messages.ContainsKey(result),
                    "the conversion counts toward the turn send cap before any sends land");
                return;
            }
            check(row.State == "held" && row.Jobs is not null && actor.Handle is not null && actor.Applied == 0 &&
                !store.Messages.ContainsKey(ticket) && store.Messages.GetValueOrDefault(result) is { Held: true, Message.FoundationJobResult: true },
                "the landed Hold keeps the original completion and removes its runnable ticket");
            if (shape is "self-release" or "poll-one")
            {
                var reads = new ActorList(store, 1);
                var first = await reads.InboxAsync(scope, target.Actor);
                var second = first.Next is { } next ? await reads.InboxAsync(scope, target.Actor, next) : null;
                check(first.Items is [{ Kind: ActorCore.Kinds.JobFinished, State: Contract.DeliveryState.Held }] &&
                    second?.Items is [{ Kind: "release" }] && second.Next is null,
                    "paged inbox inspection agrees with delivery order across the held result and stimulus");
            }

            if (shape is "singleton" or "singleton-cancel")
            {
                var child = store.Messages.Values.Single(delivery => delivery.Message.Kind == Kinds.Start).Message.Target.Id;
                if (shape == "singleton-cancel" && !flaws.HasFlag(Flaw.HoldRetainsJobTicket))
                {
                    var checkpoint = new TurnCommit(row.Id, row with { Revision = row.Revision + 1 }, row.Revision,
                        [], [], [], [], [], Json.Write(new[] { "must not land" })) { FoundationReleasedHolds = [result] };
                    var differentTurn = new TurnCommit(child, null, null, [result], [], [], [], [], null);
                    var fence = worker.Fences.Single();
                    var batch = new CommitBatch(fence.Partition, fence.Epoch, fence.Position, TimeSpan.FromSeconds(10),
                        false, [differentTurn, checkpoint], [], []);
                    var refused = false;
                    try { await store.CommitAsync(batch); }
                    catch (StoreException error) when (error.Failure == Failure.Definite) { refused = true; }
                    check(refused && store.Instances[row.Id].Revision == row.Revision && store.Messages.GetValueOrDefault(result) is { Held: true } &&
                        !store.Journal.Values.Any(entry => entry.Revision > row.Revision && entry.Instance == row.Id),
                        "a cross-turn consume and release conflict is refused before any write");
                }
                await worker.PollAsync();
                await worker.LoadAsync();
                worker.RunTurn(child);
                await worker.FlushAsync();
                await worker.PollAsync();
                await worker.LoadAsync();
                worker.RunTurn(row.Id);
                await worker.FlushAsync();
                if (shape == "singleton-cancel")
                {
                    check(worker.Owns && store.Instances[row.Id] is { State: "cancelled job", Jobs: null } &&
                        !store.Messages.ContainsKey(result) && actor.Applied == 0 &&
                        store.Messages.Values.Count(message => message.Message.Kind == "committed-side-effect") == 1 &&
                        store.Journal.Values.Count(entry => entry.Entries == Json.Write(new[] { "cancelled in child notice" })) == 1,
                        "the singleton cancel lands atomically and adds no release for the consumed result");
                    return;
                }
                check(store.Instances[row.Id].State == "released" && store.Messages.GetValueOrDefault(result) is { Held: false },
                    "the singleton child notice durably releases the completion in its own commit");
            }

            if (withCut)
            {
                if (shape == "cut-same-owner") await Pump(owner);
                else
                {
                    await owner.DisposeAsync();
                    await using var takeover = (await new DurableHost([WorkerFor("successor")]).ActivateAsync(0))!;
                    await Pump(takeover);
                }
                check(actor.Offers.TakeLast(2).SequenceEqual(["job-finished,release", "engine.terminate"]) &&
                    actor.Applied == 1 && actor.Entries == 1 && store.Instances[row.Id] is { State: "original", Status: InstanceStatus.Cancelled },
                    "the completion and its release precede the later terminate");
                return;
            }

            // Stand-down changes the epoch without relying on real time or a test delay.
            await owner.DisposeAsync();
            await using var successor = (await new DurableHost([WorkerFor("successor")]).ActivateAsync(0))!;
            var offered = actor.Offers.Count;
            if (shape == "outside-release")
            {
                await Pump(successor);
                check(actor.Offers.Count == offered, "a cold owner waits for a stimulus before offering the held completion");
                await edge.SendAsync(scope, target, "release", "release");
            }
            await Pump(successor);
            check(actor.Offers.Skip(offered).SequenceEqual([shape == "singleton" ? "job-finished" : "job-finished,release"]),
                "the first successor turn offers the held completion before its release");
            check(store.Instances[row.Id] is { State: "original", Jobs: null } &&
                actor.Entries == 1 && actor.Applied == 1 && actor.Handle == actor.AppliedHandle &&
                !store.Messages.ContainsKey(ticket) && !store.Messages.ContainsKey(result),
                "the successor applies the original payload under the same handle once without running the job");
        }
        finally
        {
            await owner.DisposeAsync();
            if (request is not null)
            {
                await http.CancelAsync();
                try { await request; }
                catch (OperationCanceledException) when (http.IsCancellationRequested) { }
            }
        }
    }

    private static async Task Pump(IScopeActivation owner)
    {
        for (var step = 0; step < 15; step++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
            await Task.Yield();
        }
    }

    private sealed class Probe(string shape) : ActorCore.IActorType
    {
        public string Type => "hold-job-result";
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource ReleaseFresh { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource EnteredHold { get; } = new();
        public TaskCompletionSource FinishHold { get; } = new();
        public int Entries { get; private set; }
        public int Applied { get; private set; }
        public string? Handle { get; private set; }
        public string? AppliedHandle { get; private set; }
        public List<string> Offers { get; } = [];

        public async ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            if (turn.Header.TypeData == "child")
            {
                turn.End(ActorCore.ActorStatus.Finished);
                return;
            }
            Offers.Add(string.Join(',', turn.Inbox.Select(item => item.Kind)));
            foreach (var message in turn.Inbox)
                switch (message.Kind)
                {
                    case ActorCore.Kinds.Start:
                        turn.StartJob(JobKey, timeout: shape is "pending-cancel" or "start-cancel" ? TimeSpan.FromSeconds(10) : null);
                        if (shape == "start-cancel")
                        {
                            turn.CancelJob(JobKey);
                            turn.State = "dropped job";
                        }
                        break;
                    case ActorCore.Kinds.ChildFinished:
                        if (shape == "singleton-cancel")
                        {
                            turn.CancelJob(JobKey);
                            turn.Send(turn.Header.Ref, "committed-side-effect", dueAt: turn.Now + 1000);
                            turn.Record("cancelled in child notice");
                        }
                        turn.State = shape == "singleton-cancel" ? "cancelled job" : "released";
                        break;
                    case "fresh-job":
                        turn.StartJob(JobKey, arguments: "\"fresh\"");
                        break;
                    case "start-two-cancel":
                        turn.StartJob("first", timeout: TimeSpan.FromSeconds(10));
                        turn.StartJob("second", timeout: TimeSpan.FromSeconds(10));
                        turn.CancelJob("first");
                        turn.CancelJob("second");
                        turn.State = "dropped two";
                        break;
                    case "replace-job":
                        turn.CancelJob(JobKey);
                        turn.StartJob(JobKey, arguments: "\"replacement\"", timeout: TimeSpan.FromSeconds(10));
                        turn.State = "replaced job";
                        break;
                    case "cancel":
                        turn.CancelJob(JobKey);
                        turn.State = "cancelled job";
                        break;
                    case ActorCore.Kinds.Terminate:
                        turn.End(ActorCore.ActorStatus.Cancelled);
                        break;
                    case ActorCore.Kinds.JobFinished:
                        if (shape is not ("replace-pending" or "legacy-result") && turn.State != "released" && !turn.Inbox.Any(input => input.Kind == "release"))
                        {
                            if (Handle is null && shape is "self-release" or "poll-one") turn.Send(turn.Header.Ref, "release");
                            if (Handle is null && shape is "singleton" or "singleton-cancel") turn.Start(new(Type, "child", null));
                            if (shape == "send-cap")
                                for (var i = 0; i < 10_000; i++) turn.Send(turn.Header.Ref, "overflow");
                            Handle ??= message.Id;
                            turn.State = "held";
                            turn.Hold(message);
                            if (shape.StartsWith("cut-", StringComparison.Ordinal))
                            {
                                EnteredHold.TrySetResult();
                                await FinishHold.Task;
                            }
                        }
                        else
                        {
                            var result = Json.Read<ActorCore.JobFinished>(message.Payload!);
                            Applied++;
                            AppliedHandle = message.Id;
                            turn.State = result.Error ?? Json.Read<string>(result.Result!);
                        }
                        break;
                }
        }

        public async ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken)
        {
            if (++Entries > 1 && shape != "replace-pending") return "substituted";
            if (shape == "replace-pending")
            {
                var label = job.Arguments is { } args ? Json.Read<string>(args) : "initial";
                await (label == "fresh" ? ReleaseFresh : Release).Task.WaitAsync(cancellationToken);
                return label;
            }
            await Release.Task.WaitAsync(cancellationToken);
            return "original";
        }

        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }
}
