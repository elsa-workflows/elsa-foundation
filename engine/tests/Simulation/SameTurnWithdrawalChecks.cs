using Elsa.Workflows.Engine.SampleActors;

namespace Elsa.Workflows.Engine.Simulation;

// #6923: an actor whose row was never written drops a wait it subscribes and withdraws in one turn. The commit it then skips
// would have applied the turn's withdrawals after its subscribes, so the result must equal that order on every sequence.
internal static class SameTurnWithdrawalChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        const string actor = "0/withdrawing";
        var store = new InMemoryStore(1, () => 1_700_000_000_000);
        var worker = new Worker("same-turn-withdrawal", 0, store, new WorkflowInstance([]));
        await using var active = (await new DurableHost([worker]).ActivateAsync(0))!;
        var checkpoint = new InstanceRow(actor, "probe", "none", InstanceStatus.Running, "null", 1, null);

        DurableTurn First() => new(new TurnInput(worker, new Slot(), actor, [], 0, new("model", "definition"), worker.Now));
        DurableTurn InMemory() => new(new TurnInput(worker, new Slot { Row = checkpoint, Loaded = true, Unwritten = true }, actor, [], 0, null,
            worker.Now));
        DurableTurn Durable() => new(new TurnInput(worker, new Slot { Row = checkpoint, Loaded = true }, actor, [], 0, null, worker.Now));
        TurnOutcome Seal(DurableTurn turn) => turn.Seal(turn.Outcome(InstanceStatus.Running), checkpoint, null, null);
        static bool Meets(TurnOutcome outcome) => outcome.Sent.Any(sent => sent.Kind == Kinds.Meet);

        var dropped = First();
        dropped.Subscribe("order", "wait-1");
        dropped.Subscribe("other", "wait-2");
        dropped.Unsubscribe("order", "wait-1");
        var droppedOutcome = Seal(dropped);
        check(droppedOutcome.Subscribed is [{ Key: "other", Wait: "wait-2" }] && droppedOutcome.Unsubscribed.Count == 0,
            "a first turn that subscribes and withdraws a wait drops both and keeps its other wait");

        var again = First();
        again.Subscribe("order", "wait-1");
        again.Unsubscribe("order", "wait-1");
        again.Subscribe("order", "wait-1");
        var againOutcome = Seal(again);
        check(againOutcome.Subscribed.Count == 0 && againOutcome.Unsubscribed.Count == 0,
            "a first turn that subscribes a wait again after withdrawing it ends withdrawn, as a commit would apply it");

        var twice = First();
        twice.Subscribe("order", "wait-1", keep: true);
        twice.Subscribe("order", "wait-1", keep: true);
        twice.Unsubscribe("order", "wait-1");
        var twiceOutcome = Seal(twice);
        check(twiceOutcome.Subscribed.Count == 0 && twiceOutcome.Unsubscribed.Count == 0 && !Meets(twiceOutcome),
            "one withdrawal drops every subscribe of that wait in a first turn, kept ones included, and asks for no kept events");

        var kept = First();
        kept.Subscribe("order", "wait-1", keep: true);
        var keptOutcome = Seal(kept);
        check(keptOutcome.Subscribed.Count == 1 && Meets(keptOutcome),
            "a kept wait a first turn does not withdraw still asks for its kept events");

        var foreign = First();
        foreign.Subscribe("order", "wait-1");
        foreign.Unsubscribe("order", "wait-2");
        var foreignOutcome = Seal(foreign);
        check(foreignOutcome.Subscribed.Count == 1 && foreignOutcome.Unsubscribed is [{ Wait: "wait-2" }],
            "a first turn that withdraws a wait it did not subscribe still records the withdrawal");

        var unwritten = InMemory();
        unwritten.Subscribe("order", "wait-1");
        unwritten.Unsubscribe("order", "wait-1");
        var unwrittenOutcome = Seal(unwritten);
        check(unwrittenOutcome.Subscribed.Count == 0 && unwrittenOutcome.Unsubscribed.Count == 0,
            "a later turn of an actor whose row is still only in memory drops a wait it subscribes and withdraws");

        var durable = Durable();
        durable.Subscribe("order", "wait-1");
        durable.Unsubscribe("order", "wait-1");
        var durableOutcome = Seal(durable);
        check(durableOutcome.Subscribed.Count == 1 && durableOutcome.Unsubscribed.Count == 1,
            "a turn with a stored row keeps both rows for the commit to apply");
    }
}
