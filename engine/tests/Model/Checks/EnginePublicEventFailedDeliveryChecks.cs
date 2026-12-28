using System.Text.Json;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class EngineAuthoredEventChecks
{
    internal static async Task<int> RunFailedPublicEventRecoveryAsync(string provider, bool retry)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        var token = stop.Token;
        var scope = ContractScopes.Bind("public-park-recovery");
        var model = new FailedPublicEventActor();
        var directory = Directory.CreateTempSubdirectory("public-park-recovery");
        try
        {
            var (open, ingress, reads, owner, _, restart) = await OpenAsync(model, provider,
                Path.Combine(directory.FullName, "store.db"), token, protectsStarts: true,
                deduplicationWindow: TimeSpan.FromSeconds(5),
                authorizeOperator: (called, _, kind) => called == scope && kind == ActorCore.Kinds.Recover);
            await using var first = owner;
            var started = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(model.Type, "public-park-fixture", null)),
                "start", ActorCore.Kinds.Start, null, cancellationToken: token);
            var actor = started.Actor ?? throw new InvalidOperationException($"Fixture start was refused: {started}");
            var target = new ActorCore.Target.Ref(actor);
            var topic = new ActorCore.Target.Event(FailedPublicEventActor.Topic);
            var qualified = scope.Tenant + "_" + FailedPublicEventActor.Topic;

            await UntilAsync(async () =>
            {
                await using var db = open();
                return await db.Subscriptions.AnyAsync(wait => wait.Key == qualified, token);
            });
            var rollingWindow = new ActorCore.AddOptions(KeepFor: TimeSpan.FromSeconds(5));
            Check((await ingress.SendAsync(scope, topic, FailedPublicEventActor.FailedId, "ignored",
                FailedPublicEventActor.OriginalPayload, rollingWindow, token)).Outcome == ActorCore.AdmissionOutcome.Accepted,
                "the public event is admitted before its callback fails");
            Contract.ActorView? parked = null;
            await UntilAsync(async () =>
            {
                parked = await reads.GetAsync(scope, actor, token);
                return parked is { Header.Status: ActorCore.ActorStatus.Faulted, Park: not null };
            });

            await first.DisposeAsync();
            model.Repair();
            await using (var successor = await restart(token))
            {
                var selection = parked!.Selection!;
                Check(await ((Contract.IActorParkInboxReads)reads).CanRetryParkDeliveryAsync(scope, actor, selection, token),
                    "the selected Park still offers the exact public event after owner replacement");
                var resume = JsonSerializer.Serialize(new ActorCore.OperatorCommand(selection,
                    retry ? ActorCore.RecoverMode.Retry : ActorCore.RecoverMode.Resume, ExpectedTarget: actor));
                Check((await ingress.SendAsync(scope, target, "operator", ActorCore.Kinds.Recover, resume, cancellationToken: token)).Outcome ==
                    ActorCore.AdmissionOutcome.Accepted, "the owner admits the chosen recovery mode");
                await UntilAsync(async () => await reads.GetAsync(scope, actor, token) is
                    { Header.Status: ActorCore.ActorStatus.Running, Park: null } view &&
                    (!retry || view.Header.TypeData == "original"));
                if (retry)
                {
                    Check(await reads.GetAsync(scope, actor, token) is { Header.TypeData: "original" },
                        "Retry delivers the original event ID, wait and payload exactly once");
                    return 0;
                }
            }

            // Pause past the actual public dedup window before starting the replacement owner.
            await Task.Delay(TimeSpan.FromSeconds(5.1), token);
            await using var reopened = await restart(token);
            var request = new ActorCore.RequestOptions(null, await ReplyClockAsync(open, token) + 10_000);
            var held = await ingress.RequestAsync(scope, topic, FailedPublicEventActor.FailedId, "ignored",
                "later held body", null, request, token);
            Check(held is { Error: "no waiter" }, $"the skipped wait refuses the expired ID on the held Event route ({held.Error})");
            var single = new ActorCore.Target.Event(FailedPublicEventActor.Topic) { SingleWait = true };
            var heldSingle = await ingress.RequestAsync(scope, single, FailedPublicEventActor.FailedId, "ignored",
                "later held body", null, request, token);
            Check(heldSingle is { Error: "no waiter" }, "single-wait admission also refuses the skipped event");
            var related = await ingress.RequestAsync(scope, single, "held-control", "ignored", null, null, request, token);
            Check(related is { Channel: "control", Error: null }, "a distinct held request reaches the restored wait");
            var reissued = await ingress.SendAsync(scope, topic, FailedPublicEventActor.FailedId, "ignored", "later body",
                rollingWindow, token);
            Check(reissued.Outcome == ActorCore.AdmissionOutcome.Accepted,
                $"the identical business event is admitted again after ordinary expiry ({reissued.Outcome})");
            Check((await ingress.SendAsync(scope, topic, "next", "ignored", null, rollingWindow, token)).Outcome ==
                ActorCore.AdmissionOutcome.Accepted, "a different event can still reach the restored wait");
            await UntilAsync(async () =>
            {
                var current = await reads.GetAsync(scope, actor, token);
                if (current?.Park is not null) throw new InvalidOperationException("The selected callback ran again after Resume.");
                return current is { Header.Status: ActorCore.ActorStatus.Finished, Header.TypeData: "next" };
            });
            Check(model.FailedInvocations == 1, "Resume suppresses the failed event after reopening and dedup expiry");
            return 0;

            async Task UntilAsync(Func<Task<bool>> condition)
            {
                while (!await condition()) await Task.Delay(20, token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class FailedPublicEventActor : ActorCore.IActorType
    {
        internal const string Topic = "recovery-events";
        internal const string FailedId = "failed-business-event";
        internal const string OriginalPayload = """{"original":true}""";
        private const string Wait = "wait";
        private int repaired;
        private int failedInvocations;

        internal int FailedInvocations => Volatile.Read(ref failedInvocations);
        internal void Repair() => Volatile.Write(ref repaired, 1);
        public string Type => "public-park-recovery";
        public bool Withholds(ActorCore.ActorHeader header) => false;

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            foreach (var delivery in turn.Inbox)
            {
                if (delivery.Kind == ActorCore.Kinds.Start)
                {
                    turn.State = "{}";
                    turn.Subscribe(Topic, Wait, keep: true);
                }
                if (delivery.Event is { Wait: Wait, Id: FailedId })
                {
                    var invocation = Interlocked.Increment(ref failedInvocations);
                    if (Volatile.Read(ref repaired) == 0) throw new InvalidOperationException("deliberate public delivery failure");
                    if (invocation != 2 || delivery.Payload != OriginalPayload)
                        throw new InvalidOperationException("The delivery differs from the original occurrence.");
                    turn.SetHeader("original", turn.Header.Labels);
                }
                if (delivery.Event is { Wait: Wait, Id: "held-control" })
                    turn.Reply(delivery, "control", "held-control");
                if (delivery.Event is { Wait: Wait, Id: "next" })
                {
                    turn.SetHeader("next", turn.Header.Labels);
                    turn.End(ActorCore.ActorStatus.Finished);
                }
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => throw new NotSupportedException();
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) =>
            new([], [], [new(Topic, Wait, Keep: true)]);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }
}
