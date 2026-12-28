using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Simulation;

internal static class FoundationMigrationDispatchChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        const long initial = 1_702_500_000_000;
        const string key = "invoice-9";
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("migration");
        var probe = new Probe();
        var edge = new InMemoryIngress(store, new Requests("migration-dispatch"), "migration-dispatch",
            (_, kind) => kind is ActorCore.Kinds.Migrate or ActorCore.Kinds.Delete);
        var reads = new ActorList(store, 10);
        var source = new ActorCore.StartSpec(probe.Type, "source");
        var targetKey = new ActorCore.Target.Key(key, source);
        var shortReuse = new ActorCore.AddOptions(KeepFor: TimeSpan.FromMilliseconds(2));
        var original = (await edge.SendAsync(scope, targetKey, "first", ActorCore.Kinds.Start, options: shortReuse)).Actor!.Value;
        var peer = (await edge.SendAsync(scope, new ActorCore.Target.Key("peer", source), "peer", ActorCore.Kinds.Start)).Actor!.Value;
        var plan = (await edge.SendAsync(scope, new ActorCore.Target.Start(source with { TypeData = "plan" }), "plan", ActorCore.Kinds.Start)).Actor!.Value;
        await using var first = await Owner("migration-first");
        await Pump(first);

        var page = await reads.ListAsync(scope, new Contract.ActorQuery(Status: ActorCore.ActorStatus.Running));
        var batch = page.Items.Where(view => view.Header.TypeData == "source").Select(view => view.Header.Ref).ToArray();
        await edge.SendAsync(scope, new ActorCore.Target.Ref(plan), "selection", "record-selection", Json.Write(batch));
        await Pump(first);
        var selectedLives = ReadPlan().Selected;
        var recorded = selectedLives.Count == 2 && selectedLives.Contains(original) && selectedLives.Contains(peer);
        check(recorded, "MP1 the plan commits the exact source lives from the read model");
        if (!recorded) return;

        var latePayload = Json.Write(new Migration(plan, "source", "late-target"));
        var late = await edge.SendAsync(scope, new ActorCore.Target.Ref(original), "delayed", ActorCore.Kinds.Migrate, latePayload,
            new ActorCore.AddOptions(DueAt: initial + 20));
        var physical = store.FoundationTarget(scope.Tenant, original.Id)!;
        var delayed = store.Messages.Values.SingleOrDefault(row => row.Message.Id == "delayed");
        var admitted = late is { Outcome: ActorCore.AdmissionOutcome.Accepted } && late.Actor == original &&
            delayed is { Done: false, Message.TargetCreation: 1 } && delayed.Message.Target.Id == physical.Id;
        check(admitted, "MP2 the delayed admission is pinned to creation one before the key is retired");
        if (!admitted) return;
        var delayedKey = delayed!.Message.InboxKey;
        var delayedSeq = delayed.Seq;

        await edge.SendAsync(scope, new ActorCore.Target.Ref(original), "finish", "finish");
        await Pump(first);
        var selection = (await reads.GetAsync(scope, original))!.Selection!;
        await edge.SendAsync(scope, new ActorCore.Target.Ref(original), "delete", ActorCore.Kinds.Delete,
            Json.Write(new ActorCore.OperatorCommand(selection)));
        await Pump(first);
        now += 3;
        var replacement = (await edge.SendAsync(scope, targetKey, "second", ActorCore.Kinds.Start)).Actor!.Value;
        await Pump(first);
        var successorAddress = store.FoundationTarget(scope.Tenant, replacement.Id);
        check(replacement != original && successorAddress == new CreationAddress(physical.Id, 2),
            "MP2 the same caller key returns a different exact ref on the same physical actor");
        await first.DisposeAsync();

        await using var successor = await Owner("migration-second");
        var payload = Json.Write(new Migration(plan, "source", "target"));
        var admissions = new Dictionary<ActorCore.ActorRef, ActorCore.Admission>();
        foreach (var selected in ReadPlan().Selected)
        {
            var request = new ActorCore.Target.Ref(selected);
            admissions.Add(selected, await edge.SendAsync(scope, request, "batch/" + selected.Id, ActorCore.Kinds.Migrate, payload));
        }
        check(admissions[original] is { Outcome: ActorCore.AdmissionOutcome.Refused, Actor: null } &&
            admissions[peer] is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: { } exact } && exact == peer,
            "MP1 MP2 the outside dispatcher uses each recorded ref and refuses the already retired life");
        check(store.Messages.TryGetValue(delayedKey, out var beforeDue) &&
            beforeDue is { Done: false, Message.TargetCreation: 1 } && beforeDue.Message.Due == initial + 20 &&
            beforeDue.Seq == delayedSeq && beforeDue.Message.Target.Id == physical.Id,
            "MP2 the exact admitted inbox row is still pending after recreation and takeover, before it is due");
        now = initial + 20;
        await Pump(successor);

        check(ReadPlan().Outcomes is [var migrated] && migrated == peer &&
            (await reads.GetAsync(scope, peer)) is { Header.TypeData: "target" } &&
            (await reads.GetAsync(scope, replacement)) is { Header.TypeData: "source" } &&
            store.Messages.TryGetValue(delayedKey, out var settled) &&
            settled is { Done: true, Message.TargetCreation: 1 } && settled.Seq == delayedSeq,
            "MP1 MP2 only the selected peer migrates and records an outcome after takeover and delayed predecessor delivery");

        PlanState ReadPlan() => Json.Read<PlanState>(store.ReadFoundationActor(scope.Tenant, plan.Id).Actor!.Row.State);

        async Task<IScopeActivation> Owner(string node)
        {
            var worker = new Worker(node, 0, store, new ActorAdapter(store, probe),
                new WorkerOptions { Monotonic = () => now - initial });
            return (await new DurableHost([worker]).ActivateAsync(0))!;
        }
    }

    private static async Task Pump(IScopeActivation owner)
    {
        for (var pass = 0; pass < 30; pass++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
            await Task.Yield();
        }
    }

    private sealed record Migration(ActorCore.ActorRef Plan, string From, string To);
    private sealed record PlanState(List<ActorCore.ActorRef> Selected, List<ActorCore.ActorRef> Outcomes);

    private sealed class Probe : ActorCore.IActorType
    {
        public string Type => "migration-dispatch";

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            var state = turn.State is null ? new PlanState([], []) : Json.Read<PlanState>(turn.State);
            foreach (var message in turn.Inbox)
            {
                switch (message)
                {
                    case { Kind: "finish" }:
                        turn.End(ActorCore.ActorStatus.Finished);
                        break;
                    case { Kind: ActorCore.Kinds.Migrate, Payload: { } payload }:
                        var migration = Json.Read<Migration>(payload);
                        if (turn.Header.TypeData != migration.From) break;
                        turn.SetHeader(migration.To, turn.Header.Labels);
                        turn.Send(migration.Plan, "outcome", Json.Write(turn.Header.Ref));
                        break;
                    case { Kind: "record-selection", Payload: { } selection }:
                        state = state with { Selected = Json.Read<List<ActorCore.ActorRef>>(selection) };
                        break;
                    case { Kind: "outcome", Payload: { } outcome }:
                        state.Outcomes.Add(Json.Read<ActorCore.ActorRef>(outcome));
                        break;
                }
            }
            turn.State = Json.Write(state);
            return default;
        }

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => new((object?)null);
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }
}
