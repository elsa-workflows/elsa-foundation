using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Simulation;

internal static class OperatorIngressChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        const long now = 1_701_000_000_000;
        var store = new InMemoryStore(1, () => now);
        var requests = new Requests("operators");
        var scope = ContractScopes.Bind("acme");
        var foreign = ContractScopes.Bind("other");
        ActorCore.IIngress ordinary = new InMemoryIngress(store, requests, "operator-owner");
        ActorCore.IIngress operators = new InMemoryIngress(store, requests, "operator-owner", (selected, _) => selected == scope || selected == foreign);
        Contract.IActorReads reads = new ActorList(store, 10);
        var model = new Probe();
        var worker = new Worker("operator-owner", 0, store, new ActorAdapter(store, model, (requests, "operator-owner")),
            new WorkerOptions { Monotonic = () => 0, Transport = new Replies(requests) });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;

        var start = await ordinary.SendAsync(scope, new ActorCore.Target.Key("Invoice", new("operator-probe", "ready")),
            "start", ActorCore.Kinds.Start);
        var reference = start.Actor!.Value;
        var exact = new ActorCore.Target.Ref(reference);
        var beforeBirth = await operators.SendAsync(scope, exact, "early-migrate", ActorCore.Kinds.Migrate);
        await Pump(owner);
        check(beforeBirth is { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: var accepted } && accepted == reference &&
            ReadState().SequenceEqual(["start", ActorCore.Kinds.Migrate]),
            "a control without a selection can address the tenant's admitted creator before its first turn");

        var unbound = await ordinary.SendAsync(scope, exact, "no-operator", ActorCore.Kinds.Suspend);
        var cross = await operators.SendAsync(foreign, exact, "foreign-operator", ActorCore.Kinds.Suspend);
        check(unbound.Outcome == ActorCore.AdmissionOutcome.Refused && cross.Outcome == ActorCore.AdmissionOutcome.Refused,
            "control admission requires the trusted host's authority in the exact tenant");
        check((await operators.SendAsync(scope, new ActorCore.Target.Key("INVOICE"), "suspend", ActorCore.Kinds.Suspend)).Actor == reference,
            "authorized key-based control admission resolves the exact life");
        await ordinary.SendAsync(scope, exact, "ordinary", "ordinary");
        await operators.SendAsync(scope, exact, "migrate", ActorCore.Kinds.Migrate);
        await Pump(owner);
        var withheld = ReadState();
        check(withheld.SequenceEqual(["start", ActorCore.Kinds.Migrate, ActorCore.Kinds.Suspend, ActorCore.Kinds.Migrate]),
            "trusted migrate passes withholding alone while later ordinary input stays queued");
        await operators.SendAsync(scope, exact, "resume", ActorCore.Kinds.Resume);
        await Pump(owner);
        check(ReadState().SequenceEqual(["start", ActorCore.Kinds.Migrate, ActorCore.Kinds.Suspend, ActorCore.Kinds.Migrate, ActorCore.Kinds.Resume, "ordinary"]),
            "resume is delivered alone and the withheld input then progresses");

        var liveView = await reads.GetAsync(scope, reference);
        var liveSelection = Json.Write(new ActorCore.OperatorCommand(liveView!.Selection!));
        await ordinary.SendAsync(scope, exact, "finish", "finish");
        var lateTerminate = operators.RequestAsync(scope, exact, "late-terminate", ActorCore.Kinds.Terminate, liveSelection, null,
            new(null, now + 100)).AsTask();
        await Pump(owner);
        check(await lateTerminate.WaitAsync(TimeSpan.FromSeconds(2)) is { Error: "stale selection" } &&
            (await reads.GetAsync(scope, reference))?.Header.Status == ActorCore.ActorStatus.Finished &&
            !ReadState().Contains(ActorCore.Kinds.Terminate),
            "a terminate accepted while running is fenced off when an earlier input lands the end mark");

        var invalidDelete = await operators.SendAsync(scope, exact, "delete-old-selection", ActorCore.Kinds.Delete, liveSelection);
        check(invalidDelete is { Outcome: ActorCore.AdmissionOutcome.Refused, Reason: ActorCore.RefusalReason.StaleSelection },
            "an already stale selection is refused at admission");

        var ended = await reads.GetAsync(scope, reference);
        var endedSelection = Json.Write(new ActorCore.OperatorCommand(ended!.Selection!));
        model.Protect = true;
        var protectedDelete = operators.RequestAsync(scope, exact, "protected", ActorCore.Kinds.Delete, endedSelection, null,
            new(null, now + 100)).AsTask();
        await Pump(owner);
        check(await protectedDelete.WaitAsync(TimeSpan.FromSeconds(2)) is { Error: "protected" } &&
            (await reads.GetAsync(scope, reference))?.Header.Status == ActorCore.ActorStatus.Finished,
            "the committed ended actor retains its exact life when its type protects deletion");
        model.ThrowProtection = true;
        var throwingDelete = operators.RequestAsync(scope, exact, "throwing-hook", ActorCore.Kinds.Delete, endedSelection, null,
            new(null, now + 100)).AsTask();
        await Pump(owner);
        check(await throwingDelete.WaitAsync(TimeSpan.FromSeconds(2)) is { Error: "protection unavailable" } &&
            (await reads.GetAsync(scope, reference))?.Header.Status == ActorCore.ActorStatus.Finished,
            "a throwing deletion hook refuses without stranding the owner or changing the ended checkpoint");
        model.ThrowProtection = false;
        model.Protect = false;
        await operators.SendAsync(scope, exact, "allowed", ActorCore.Kinds.Delete, endedSelection);
        await Pump(owner);
        check(await reads.GetAsync(scope, reference) is null && store.Instances.Values.Single().Retired,
            "an authorized fresh selection retires the ended life through a real fenced delete");

        await CheckTerminalMark(check);

        List<string> ReadState() => Json.Read<List<string>>(store.ReadFoundationActor(scope.Tenant, reference.Id).Actor!.Row.State);
    }

    private static async Task CheckTerminalMark(Action<bool, string> check)
    {
        const long initial = 1_701_000_010_000;
        var now = initial;
        var store = new InMemoryStore(1, () => now);
        var scope = ContractScopes.Bind("terminal-mark");
        var edge = new InMemoryIngress(store, new Requests("terminal-mark"), "terminal-mark");
        var worker = new Worker("terminal-mark", 0, store, new ActorAdapter(store, new Probe()), new WorkerOptions { Monotonic = () => now - initial });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var started = await edge.SendAsync(scope, new ActorCore.Target.Start(new("operator-probe", "ready")), "start", ActorCore.Kinds.Start);
        var actor = started.Actor!.Value;
        var reads = new ActorList(store, 10);
        await Pump(owner);
        var live = (await reads.GetAsync(scope, actor))!.Selection;
        await edge.SendAsync(scope, new ActorCore.Target.Ref(actor), "end", "finish");
        await Pump(owner);
        var terminal = store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!;
        var selection = (await reads.GetAsync(scope, actor))!.Selection;
        var mark = terminal.Terminal;
        check(mark == new InMemoryStore.FoundationTerminalMark(terminal.Row.Revision, now) &&
            store.MatchesFoundationSelection(scope.Tenant, actor.Id, selection) && !store.MatchesFoundationSelection(scope.Tenant, actor.Id, live),
            "the end commit stamps its revision and clock, and the previous running selection becomes stale");
        if (mark is null) return;

        var sameTimeWrongRevision = store.SealFoundationSelection(scope.Tenant, terminal with { Terminal = mark with { Revision = mark.Revision + 1 } });
        var sameRevisionWrongTime = store.SealFoundationSelection(scope.Tenant, terminal with { Terminal = mark with { At = mark.At + 1 } });
        check(!store.MatchesFoundationSelection(scope.Tenant, actor.Id, sameTimeWrongRevision) &&
            !store.MatchesFoundationSelection(scope.Tenant, actor.Id, sameRevisionWrongTime),
            "the selection rejects both a different revision at the same timestamp and a different timestamp at the same revision");

        now++;
        var fence = worker.Fences.Single();
        var row = terminal.Row;
        var metadata = new TurnCommit(row.Id, row with { Revision = row.Revision + 1 }, row.Revision, [], [], [], [], [], null);
        var saved = await store.CommitAsync(new(0, fence.Epoch, fence.Position, Defaults.Lease, false, [metadata], [], []));
        var after = store.ReadFoundationActor(scope.Tenant, actor.Id).Actor!;
        check(saved.Landed && after.Row.Revision == row.Revision + 1 && after.Terminal == mark &&
            store.MatchesFoundationSelection(scope.Tenant, actor.Id, selection),
            "a later fenced bookkeeping commit keeps the original terminal mark and its selection");

        var legacy = (await edge.SendAsync(scope, new ActorCore.Target.Start(new("operator-probe", "legacy")),
            "legacy", ActorCore.Kinds.Start)).Actor!.Value;
        await Pump(owner);
        // Seed the old persisted shape. It has creation identity and final status, with no terminal transition stamp.
        var legacyRow = store.ReadFoundationActor(scope.Tenant, legacy.Id).Actor!.Row with { Status = InstanceStatus.Finished };
        store.Instances[legacyRow.Id] = legacyRow;
        var legacyFence = worker.Fences.Single();
        var legacyUpdate = new TurnCommit(legacyRow.Id, legacyRow with { Revision = legacyRow.Revision + 1 },
            legacyRow.Revision, [], [], [], [], [], null);
        var legacySaved = await store.CommitAsync(new(0, legacyFence.Epoch, legacyFence.Position, Defaults.Lease, false, [legacyUpdate], [], []));
        var legacyRead = await reads.GetAsync(scope, legacy);
        check(legacySaved.Landed && legacyRead is { Selection: null, Header.EndedAt: null } &&
            store.ReadFoundationActor(scope.Tenant, legacy.Id).Actor!.Terminal is null,
            "bookkeeping cannot manufacture a terminal mark or a qualified selection for a legacy ended row");
    }

    public static async Task Fallback(Action<bool, string> check)
    {
        const long now = 1_701_100_000_000;
        var store = new InMemoryStore(1, () => now);
        var requests = new Requests("operator-fallback");
        var scope = ContractScopes.Bind("acme");
        ActorCore.IIngress edge = new InMemoryIngress(store, requests, "fallback", (selected, _) => selected == scope);
        Contract.IActorReads reads = new ActorList(store, 10);
        var legacy = new WorkflowInstance([new LegacyProbe()]);
        var router = new ActorTypeRouter(legacy, new Dictionary<string, IActorType> { ["operator-probe"] = new ActorAdapter(store, new Probe()) });
        var worker = new Worker("fallback", 0, store, router, new WorkerOptions { Monotonic = () => 0, Transport = new Replies(requests) });
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;

        var start = await edge.SendAsync(scope, new ActorCore.Target.Start(new("legacy-operator", "parent")), "start", ActorCore.Kinds.Start);
        var reference = start.Actor!.Value;
        var target = new ActorCore.Target.Ref(reference);
        await Pump(owner);
        var running = await reads.GetAsync(scope, reference);
        await edge.SendAsync(scope, target, "finish", "finish");
        var deleted = edge.RequestAsync(scope, target, "running-delete", ActorCore.Kinds.Delete,
            Json.Write(new ActorCore.OperatorCommand(running!.Selection!)), null, new(null, now + 100)).AsTask();
        await Pump(owner);
        check(await deleted.WaitAsync(TimeSpan.FromSeconds(2)) is { Error: "stale selection" } &&
            store.ReadFoundationActor(scope.Tenant, reference.Id).Actor is { Row: { Status: InstanceStatus.Finished, Children: not null } },
            "a mixed router fails closed before a legacy fallback can retire a live child with a stale selection");

        var ended = await reads.GetAsync(scope, reference);
        var current = edge.RequestAsync(scope, target, "ended-delete", ActorCore.Kinds.Delete,
            Json.Write(new ActorCore.OperatorCommand(ended!.Selection!)), null, new(null, now + 100)).AsTask();
        await Pump(owner);
        check(await current.WaitAsync(TimeSpan.FromSeconds(2)) is { Error: "operator unavailable" } &&
            store.ReadFoundationActor(scope.Tenant, reference.Id).Actor is { Row.Children: not null },
            "a still-current operator selection cannot bypass the guard through the legacy fallback");
    }

    private sealed class LegacyProbe : Model<List<string>>
    {
        public override string Key => "legacy-operator";

        protected override void Turn(ITurn turn, List<string> state)
        {
            if (turn.Inbox.Any(message => message.Kind == Kinds.Start) && turn.Instance.Definition == "parent")
                turn.Start(new StartSpec(Key, "child"));
            if (turn.Inbox.Any(message => message.Kind == "finish")) turn.SetStatus(InstanceStatus.Finished);
        }
    }

    private static async Task Pump(IScopeActivation owner)
    {
        for (var step = 0; step < 20; step++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
            await Task.Yield();
        }
    }

    private sealed class Replies(Requests requests) : IReplyTransport
    {
        public void Send(string node, Reply reply) => requests.Receive(reply);
    }

    private sealed class Probe : ActorCore.IActorType
    {
        public string Type => "operator-probe";
        public bool Protect { get; set; }
        public bool ThrowProtection { get; set; }
        public bool Withholds(ActorCore.ActorHeader header) => header.TypeData == "suspended";

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            var history = turn.State is null ? [] : Json.Read<List<string>>(turn.State);
            foreach (var message in turn.Inbox)
            {
                if (ActorCore.Kinds.IsCommand(message.Kind) && turn.Inbox.Count != 1)
                    throw new InvalidOperationException("A command was batched with other input.");
                if (message.Kind is ActorCore.Kinds.Suspend or ActorCore.Kinds.Resume)
                    turn.SetHeader(message.Kind == ActorCore.Kinds.Suspend ? "suspended" : "ready", turn.Header.Labels);
                if (message.Kind == "finish") turn.End(ActorCore.ActorStatus.Finished);
                history.Add(message.Kind);
            }

            turn.State = Json.Write(history);
            return default;
        }

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => new((object?)null);
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) =>
            ThrowProtection ? throw new InvalidOperationException("Unsupported stored state.") : Protect;
    }
}
