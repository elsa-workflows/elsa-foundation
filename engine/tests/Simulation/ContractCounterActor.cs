using Elsa.Actors.Counter;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Simulation;

internal static partial class ContractActorWorkload
{
    // Only the driver lives in the engine. The counter compiles against the actor contracts alone.
    private static async Task CheckCounterActor(bool terminate)
    {
        var actor = new CounterActor(recallOnTermination: true);
        string? saved = null;
        await using var driver = new ContractWorkload.InMemoryDriver(2, Flaw.None, actor,
            authorizeOperator: (_, kind) => kind == ActorCore.Kinds.Terminate,
            observeCommit: (batch, landed) =>
            {
                if (!landed) return;
                foreach (var turn in batch.Turns)
                    if (turn.Row is { } row) saved = row.State;
            });
        var scope = ContractScopes.Bind("counter");
        var start = new Contract.Target.Start(new(actor.Type, "counter"));
        var opened = await driver.Ingress.SendAsync(scope, start, "start", ActorCore.Kinds.Start);
        var reference = opened.Actor ?? throw new InvalidOperationException("The counter did not start.");
        await driver.TakeAll();
        await driver.PassAll(8);

        var target = new Contract.Target.Ref(reference);
        var sent = await driver.Ingress.SendAsync(scope, target, "input", "add", "one");
        var retry = await driver.Ingress.SendAsync(scope, target, "input", "add", "one");
        Require(sent.Outcome == Contract.AdmissionOutcome.Accepted && retry.Outcome == Contract.AdmissionOutcome.Duplicate,
            "the counter did not receive exactly one admission for the retried input");
        await driver.PassAll(8);

        var successor = new CounterActor(recallOnTermination: true);
        await driver.TakeOver(successor);
        await driver.PassAll(8);
        var view = await driver.Reads.GetAsync(scope, reference) ?? throw new InvalidOperationException("Missing counter.");
        var plan = successor.RestoreWaits(view.Header, saved ?? throw new InvalidOperationException("Missing checkpoint."));
        Require(plan is { Timers.Count: 1, Jobs.Count: 0, Subscriptions.Count: 0 },
            "the successor must reconstruct just the pending timer");
        var timer = plan.Timers[0];
        Require(timer.Due > driver.Now && (await driver.Reads.InboxAsync(scope, reference)).Items is [var pending] &&
            pending.Id == timer.Id && pending.Kind == timer.Kind && pending.Due == timer.Due,
            "the counter's restored timer disagrees with its pending delivery after takeover");
        Require(await Entries<Increment>(driver, scope, reference, nameof(Increment.Ordinal)) is [{ Token: "one", Ordinal: 1 }],
            "the counter lost or repeated the input, or fired the timer early");

        if (terminate)
        {
            var stop = await driver.Ingress.SendAsync(scope, target, "stop", ActorCore.Kinds.Terminate);
            var again = await driver.Ingress.SendAsync(scope, target, "stop-again", ActorCore.Kinds.Terminate);
            Require(stop.Outcome == Contract.AdmissionOutcome.Accepted && again.Outcome == Contract.AdmissionOutcome.Accepted,
                "the driver did not admit both terminations before the counter stopped");
            await driver.PassAll(8);
            Require(driver.Now < timer.Due && (await driver.Reads.InboxAsync(scope, reference)).Items.Count == 0,
                "the cancelled counter left a live timer in the inbox before its deadline");
            var cancelled = saved;
            var late = await driver.Ingress.SendAsync(scope, target, "late", "add", "two");
            Require(late.Outcome == Contract.AdmissionOutcome.Accepted, "the driver did not admit the late increment");
            await driver.PassAll(8);
            Require(saved == cancelled &&
                await Entries<Increment>(driver, scope, reference, nameof(Increment.Ordinal)) is [{ Token: "one", Ordinal: 1 }],
                "the cancelled counter applied a late increment");
        }
        driver.Advance(timer.Due - driver.Now);
        await driver.PassAll(8);
        var entries = await Entries<Increment>(driver, scope, reference, nameof(Increment.Ordinal));
        var final = await driver.Reads.GetAsync(scope, reference) ?? throw new InvalidOperationException("Lost counter.");
        Require(terminate
                ? final.Header.Status == ActorCore.ActorStatus.Cancelled && entries is [{ Token: "one", Ordinal: 1 }]
                : final.Header.Status == ActorCore.ActorStatus.Running &&
                  entries is [{ Token: "one", Ordinal: 1 }, { Ordinal: 2 } tick] && tick.Id == timer.Id,
            "the counter lost, repeated or applied a cancelled timer");
        Require(successor.RestoreWaits(final.Header, saved).Timers.Count == 0 &&
            (await driver.Reads.InboxAsync(scope, reference)).Items.Count == 0,
            "the counter kept the wait after firing or cancellation");
        Console.WriteLine($"Contracts-only counter passed duplicate admission and timer takeover (terminate: {terminate}).");
    }
}
