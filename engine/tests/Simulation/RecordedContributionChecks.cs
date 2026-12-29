using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Simulation;

/// <summary>Exercise the contribution sink through the reference store's ordinary and promoted inline turns.</summary>
internal static class RecordedContributionChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        const long initial = 1_715_000_000_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("recording");
        var requests = new Requests("recorder");
        var actor = new Recorder();
        var worker = new Worker("recorder", 0, store, new ActorAdapter(store, actor, (requests, "recorder"),
            supported: WorkflowContributions.Supported, mappings: InMemoryWorkflowContributions.Supported),
            new WorkerOptions { Monotonic = () => now - initial, Transport = new Replies(requests) });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        ActorCore.IIngress ingress = new InMemoryIngress(store, requests, worker.Node, (bound, _) => bound == scope, worker.InMemoryStarts);
        var started = await ingress.SendAsync(scope, new ActorCore.Target.Key("key", new(actor.Type, "worker")), "first", ActorCore.Kinds.Start);
        await Pass();
        var reference = started.Actor!.Value;
        var row = store.ReadFoundationActor(scope.Tenant, reference.Id).Actor!.Row;
        check(row.Status == InstanceStatus.Running && row.Revision == 1, "a declaring actor can record values on a worker turn");

        var address = new CreationAddress(row.Id, row.Creation);
        CheckValues(row, scope, reference);

        var other = ContractScopes.Bind("second");
        var second = await ingress.SendAsync(other, new ActorCore.Target.Key("key", new(actor.Type, "worker")), "first", ActorCore.Kinds.Start);
        await Pass();
        var peer = store.ReadFoundationActor(other.Tenant, second.Actor!.Value.Id).Actor!.Row;
        CheckValues(peer, other, second.Actor.Value);
        check(peer.Id != row.Id && store.ReadFoundationActor(other.Tenant, reference.Id).Actor is null,
            "the same caller key in another tenant cannot address the first actor");

        await ingress.SendAsync(other, new ActorCore.Target.Ref(second.Actor.Value), "skip", "skip");
        await Pass();
        check(store.Instances[peer.Id].State == "skipped" && store.RecordedValuesFor(new(peer.Id, peer.Creation)).Length == 2,
            "a declaring actor can commit its next turn without contributing");
        peer = store.Instances[peer.Id];

        var transient = new ActorCore.Target.Start(new(actor.Type, "output-only", Ephemeral: true));
        var pending = ingress.RequestAsync(scope, transient, "transient", ActorCore.Kinds.Start, null, null,
            new("caller", now + 1_000, Inline: true)).AsTask();
        var provisional = await ingress.SendAsync(scope, transient, "transient", ActorCore.Kinds.Start);
        await Pass();
        check(await pending.WaitAsync(TimeSpan.FromSeconds(2)) is { Channel: "response", Item: "ok" } &&
            provisional.Actor is { } ephemeral && store.ReadFoundationActor(scope.Tenant, ephemeral.Id).Actor is null,
            "a terminal projection alone preserves write-free inline completion");

        var target = new ActorCore.Target.Start(new(actor.Type, "inline", Ephemeral: true));
        var answer = ingress.RequestAsync(scope, target, "inline", ActorCore.Kinds.Start, null, null,
            new("caller", now + 1_000, Inline: true)).AsTask();
        var duplicate = await ingress.SendAsync(scope, target, "inline", ActorCore.Kinds.Start);
        check(duplicate.Outcome == ActorCore.AdmissionOutcome.Duplicate && store.ReadFoundationActor(scope.Tenant, duplicate.Actor!.Value.Id).Actor is null,
            "a provisional start has no published checkpoint");
        await Pass();
        var reply = await answer.WaitAsync(TimeSpan.FromSeconds(2));
        var inline = store.ReadFoundationActor(scope.Tenant, duplicate.Actor!.Value.Id).Actor?.Row;
        check(reply is { Channel: "response", Item: "ok" } && inline is { Status: InstanceStatus.Finished },
            "a value promotes an otherwise write-free inline completion");

        var promoted = duplicate.Actor.Value;
        CheckValues(inline!, scope, promoted);
        var savedOutput = store.RecordedOutputFor(new(inline!.Id, inline.Creation));
        check(savedOutput is { Names: """["visible"]""", Value: { } body } && body.AsSpan().SequenceEqual("""{"visible":1}"""u8) &&
            savedOutput.Context == new ActorCore.ActorContributionContext(scope.Tenant, promoted.Id, inline.Revision, now, 1),
            "an output between two values keeps its own ordinal, copied body and promoted checkpoint identity");
        var selection = (await new ActorList(store, 5).GetAsync(scope, promoted))!.Selection!;
        await ingress.SendAsync(scope, new ActorCore.Target.Ref(promoted), "delete", ActorCore.Kinds.Delete, Json.Write(new ActorCore.OperatorCommand(selection)));
        await Pass();
        check(store.Instances[inline!.Id].Retired && store.RecordedValuesFor(new(inline.Id, inline.Creation)).IsEmpty &&
            store.RecordedOutputFor(new(inline.Id, inline.Creation)) is null &&
            store.RecordedValuesFor(address).Length == 2, "qualified deletion removes only that creation's recorded values and output");

        await owner.DisposeAsync();
        now += 10;
        var lease = (await store.TakeAsync(0, "new-owner", Defaults.Lease))!;
        var position = store.Partitions[0].Position;
        var journal = store.Journal.Count;
        byte[] payload = [0x32];
        var first = Update(row, payload);
        var batch = new CommitBatch(0, lease.Epoch, position, Defaults.Lease, false, [first], [], []);
        var stale = await store.CommitAsync(batch with { Epoch = lease.Epoch - 1 });
        check(!stale.Landed && Unchanged(), "a stale owner publishes neither checkpoint nor recorded values");

        var invalid = new TurnContributions.Builder();
        // Form a valid buffer for another declaration to exercise the provider's independent rejection.
        var foreign = new ContributionRules(actor.Type, [typeof(string)], ContributionRule.For<string>(text => text));
        invalid.Add(foreign, "undeclared");
        var refused = false;
        try { await store.CommitAsync(batch with { Turns = [first with { Contributions = invalid.Seal(first.Row!) }] }); }
        catch (StoreException error) when (error.Failure == Failure.Definite) { refused = true; }
        check(refused && Unchanged(), "an undeclared contribution cannot enter a registered checkpoint");

        var premature = new TurnContributions.Builder();
        var wrongRule = new ContributionRules(actor.Type, [typeof(Contract.WorkflowOutputProjection)],
            ContributionRule.For<Contract.WorkflowOutputProjection>(output => output));
        premature.Add(wrongRule, new Contract.WorkflowOutputProjection("""["visible"]""", null));
        refused = false;
        try { await store.CommitAsync(batch with { Turns = [first with { Contributions = premature.Seal(first.Row!) }] }); }
        catch (StoreException error) when (error.Failure == Failure.Definite) { refused = true; }
        check(refused && Unchanged() && store.RecordedOutputFor(address) is null,
            "a declared output captured under a foreign rule cannot enter a running checkpoint");

        store.Refuses = candidate => candidate.Id == peer.Id;
        var rejected = false;
        try { await store.CommitAsync(batch with { Turns = [first, Update(peer, [0x33])] }); }
        catch (StoreException error) when (error.Failure == Failure.Definite) { rejected = true; }
        finally { store.Refuses = null; }
        check(rejected && Unchanged() && store.RecordedValuesFor(new(peer.Id, peer.Creation)).Length == 2,
            "refusal of the next checkpoint discards the first actor's staged rows and journal");

        var cut = new CountingStore(store, () => { }, (_, landed) =>
        {
            if (landed) throw new StoreException(Failure.Unknown, "The commit reply was lost.");
        });
        var lost = false;
        try { await cut.CommitAsync(batch); }
        catch (StoreException error) when (error.Failure == Failure.Unknown) { lost = true; }
        payload[0] = 0;
        var retry = await store.CommitAsync(batch);
        var values = store.RecordedValuesFor(address);
        check(lost && !retry.Landed && store.Instances[row.Id].Revision == 2 && store.Journal.Count == journal + 1 &&
            values.Length == 3 && values[2].Context == new ActorCore.ActorContributionContext(scope.Tenant, reference.Id, 2, now, 1) &&
            values[2].Payload is [0x32] && values[2].ExpiresAt == now + 30,
            "a lost reply and retry leave one immutable value at the new revision and one journal entry");

        bool Unchanged() => store.Instances[row.Id] == row && store.Journal.Count == journal &&
            store.Partitions[0].Position == position && store.RecordedValuesFor(address).Length == 2;

        TurnCommit Update(InstanceRow prior, byte[] bytes)
        {
            var next = prior.WithFoundationState("2") with { Revision = prior.Revision + 1 };
            var buffer = new TurnContributions.Builder();
            buffer.Add(ContributionRules.For(actor, WorkflowContributions.Supported)!,
                new Contract.ActorValueRecord(Contract.ActorRecordedValueKind.Variable, "change", "step",
                    Contract.ActorRecordedValueStatus.Recorded, bytes.Length, bytes, 30));
            return new(prior.Id, next, prior.Revision, [], [], [], [], [], "updated") { Contributions = buffer.Seal(next) };
        }

        void CheckValues(InstanceRow saved, ActorCore.BoundScope tenant, ActorCore.ActorRef actorRef)
        {
            var rows = store.RecordedValuesFor(new(saved.Id, saved.Creation));
            check(rows is [{ Key: "first", Payload: [0x31] }, { Key: "secret", Payload: null, ExpiresAt: null, Status: Contract.ActorRecordedValueStatus.Withheld }] &&
                rows[0].Context == new ActorCore.ActorContributionContext(tenant.Tenant, actorRef.Id, saved.Revision, now, 1) &&
                rows[0].ExpiresAt == now + 500 && rows[1].Context == rows[0].Context with { Ordinal = 2 },
                $"the {saved.Definition} checkpoint owns its ordered recorded and withheld values in {tenant.Tenant}");
        }

        async Task Pass()
        {
            for (var i = 0; i < 10; i++)
            {
                await owner.WokenAsync(null);
                await owner.RunAsync();
            }
        }
    }

    private sealed class Replies(Requests requests) : IReplyTransport
    {
        public void Send(string node, Reply reply) => requests.Receive(reply);
    }

    private sealed class Recorder : ActorCore.IActorType, ActorCore.IActorContributions
    {
        public string Type => "recording-probe";
        public IReadOnlyList<Type> ContributionTypes { get; } = [typeof(Contract.ActorValueRecord), typeof(Contract.WorkflowOutputProjection)];

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            if (turn.Inbox.Any(message => message.Kind == "skip"))
            {
                turn.State = "skipped";
                return default;
            }

            var sink = (ActorCore.IActorContributionSink)turn;
            if (turn.Header.TypeData == "output-only")
            {
                sink.Add(new Contract.WorkflowOutputProjection("""["visible"]""", null));
                turn.Emit("response", "ok");
                turn.End(ActorCore.ActorStatus.Finished);
                return default;
            }
            byte[] bytes = [0x31];
            sink.Add(new Contract.ActorValueRecord(Contract.ActorRecordedValueKind.Input, "first", "step",
                Contract.ActorRecordedValueStatus.Recorded, 1, bytes, 500));
            bytes[0] = 0;
            if (turn.Header.TypeData == "inline")
            {
                var body = """{"visible":1}"""u8.ToArray();
                sink.Add(new Contract.WorkflowOutputProjection("""["visible"]""", body));
                body[0] = 0;
            }
            sink.Add(new Contract.ActorValueRecord(Contract.ActorRecordedValueKind.Output, "secret", "step",
                Contract.ActorRecordedValueStatus.Withheld, 0, null, null));
            if (turn.Header.TypeData == "inline")
            {
                turn.Emit("response", "ok");
                turn.End(ActorCore.ActorStatus.Finished);
            }
            return default;
        }

        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
