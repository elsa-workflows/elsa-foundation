using System.Globalization;
using System.Text.Json;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class EngineAuthoredEventChecks
{
    internal static async Task<int> RunPublicEventRecoverAsync(string provider)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(85));
        var token = stop.Token;
        var scope = ContractScopes.Bind("kept-recover");
        var model = new KeepingRecoverActor();
        var directory = Directory.CreateTempSubdirectory("kept-recover");
        try
        {
            var (open, ingress, reads, host, _, restart) = await OpenAsync(model, provider,
                Path.Combine(directory.FullName, "store.db"), token,
                authorizeOperator: (called, _, kind) => called == scope && kind == ActorCore.Kinds.Recover);
            await using var owner = host;
            var started = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(model.Type, "recover-fixture", null)),
                "start", ActorCore.Kinds.Start, null, cancellationToken: token);
            var actor = started.Actor ?? throw new InvalidOperationException($"Fixture start was refused: {started}");
            var exact = new ActorCore.Target.Ref(actor);
            var topic = new ActorCore.Target.Event(KeepingRecoverActor.Topic);
            var qualified = scope.Tenant + "_" + KeepingRecoverActor.Topic;

            await UntilAsync(async () =>
            {
                await using var db = open();
                return await db.Subscriptions.CountAsync(wait => wait.Key == qualified, token) == 2;
            });
            Check((await ingress.SendAsync(scope, exact, "fault", "fault", null, cancellationToken: token)).Outcome ==
                ActorCore.AdmissionOutcome.Accepted, "the actor receives a deliberate failing turn");
            Contract.ActorView? parked = null;
            await UntilAsync(async () =>
            {
                parked = await reads.GetAsync(scope, actor, token);
                return parked is { Header.Status: ActorCore.ActorStatus.Faulted, Park: not null };
            });
            await using (var db = open())
                Check(!await db.Subscriptions.AnyAsync(wait => wait.Key == qualified, token), "Park removes both waits");

            // A page with no eligible publication still advances. Zero-window publications expire before Recover.
            for (var index = 0; index <= InMemoryStore.ParkPageLimit; index++)
            {
                var expired = await ingress.SendAsync(scope, topic, "expired-" + index, "ignored", null, cancellationToken: token);
                if (expired.Outcome != ActorCore.AdmissionOutcome.Accepted)
                    throw new InvalidOperationException($"Zero-window event {index} was refused: {expired}");
            }

            const int retainedCount = 2 * InMemoryStore.ParkPageLimit + 1;
            var retain = new ActorCore.AddOptions(KeepFor: TimeSpan.FromMinutes(5));
            for (var index = 0; index < retainedCount; index++)
            {
                var admission = await ingress.SendAsync(scope, topic, KeepingRecoverActor.RetainedPrefix + index, "ignored",
                    KeepingRecoverActor.RetainedPayload(index), retain, token);
                if (admission.Outcome != ActorCore.AdmissionOutcome.Accepted)
                    throw new InvalidOperationException($"Retained event {index} was refused: {admission}");
            }

            // A reopened wait may still receive an event whose matching is outstanding, so every publication settles first.
            await MatchedAsync(open, token);
            var command = JsonSerializer.Serialize(new ActorCore.OperatorCommand(parked!.Selection, ExpectedTarget: actor));
            Check((await ingress.SendAsync(scope, exact, "recover", ActorCore.Kinds.Recover, command, cancellationToken: token)).Outcome ==
                ActorCore.AdmissionOutcome.Accepted, "Recover accepts the exact Park selection");
            await UntilAsync(async () =>
            {
                var view = await reads.GetAsync(scope, actor, token);
                if (view?.Header.Status == ActorCore.ActorStatus.Faulted &&
                    (await reads.TailAsync(scope, actor, cancellationToken: token)).Items.Any(item =>
                        item.Entry.Contains("recover", StringComparison.Ordinal) && item.Entry.Contains("refused", StringComparison.Ordinal)))
                    throw new InvalidOperationException("The provider refused a valid keeping Recover plan.");
                return view is { Header.Status: ActorCore.ActorStatus.Running, Park: null };
            });
            Check((await ingress.SendAsync(scope, topic, "after-open", "ignored", null, cancellationToken: token)).Outcome ==
                ActorCore.AdmissionOutcome.Accepted, "the live event joins both restored waits after Recover");

            await UntilAsync(async () =>
            {
                if (await reads.GetAsync(scope, actor, token) is { Park: not null } again)
                    throw new InvalidOperationException("The recovered actor parked again: " + again.Header.Fault);
                await using var db = open();
                return await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (SELECT 1 FROM "elsa_engine_subscription"
                        WHERE "Key" = {qualified} AND "Wait" = {KeepingRecoverActor.Keeping}
                            AND "CatchAfter" > 0 AND "CatchThrough" IS NOT NULL) AS "Value"
                    """).SingleAsync(token);
            });
            await owner.DisposeAsync();
            await using (var db = open())
            {
                var checkpoint = await db.Database.SqlQuery<long>($"""
                    SELECT "CatchAfter" AS "Value" FROM "elsa_engine_subscription"
                    WHERE "Key" = {qualified} AND "Wait" = {KeepingRecoverActor.Keeping} AND "CatchThrough" IS NOT NULL
                    """).SingleAsync(token);
                Check(checkpoint > 0, "owner shutdown preserves a committed incomplete catch-up cursor");
            }

            await using var successor = await restart(token);
            var expected = $"{retainedCount + 1}:1";
            await UntilAsync(async () =>
            {
                var view = await reads.GetAsync(scope, actor, token);
                if (view?.Park is not null) throw new InvalidOperationException(view.Header.Fault);
                return view?.Header.TypeData == expected;
            });
            await using (var db = open())
            {
                var settled = await db.Database.SqlQuery<bool>($"""
                    SELECT count(*) = 1 AND count("CatchThrough") = 0 AS "Value"
                    FROM "elsa_engine_subscription" WHERE "Key" = {qualified} AND "Registration" IS NOT NULL
                    """).SingleAsync(token);
                Check(settled, "restart finishes exactly one keeping cursor; the ordinary wait receives only the new event");
            }
            return 0;

            async Task UntilAsync(Func<Task<bool>> done)
            {
                while (!await done()) await Task.Delay(20, token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class KeepingRecoverActor : ActorCore.IActorType
    {
        internal const string Topic = "recover-events";
        internal const string Keeping = "keeping";
        internal const string RetainedPrefix = "parked-";
        internal static string RetainedPayload(int index) => index % 2 == 0 ? "\"<raw>" : "kept\0\uD800";
        private const string Ordinary = "ordinary";

        public string Type => "kept-recover-check";
        public bool Withholds(ActorCore.ActorHeader header) => false;

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var message in turn.Inbox)
            {
                if (message.Kind == ActorCore.Kinds.Start)
                {
                    turn.State = "[]";
                    turn.Subscribe(Topic, Keeping, keep: true);
                    turn.Subscribe(Topic, Ordinary);
                }
                if (message.Kind == "fault") throw new InvalidOperationException("deliberate fixture fault");
                if (message.Event is not { } received) continue;

                if (received.Id.StartsWith("expired-", StringComparison.Ordinal) ||
                    received.Wait != Keeping && (received.Wait != Ordinary || received.Id != "after-open"))
                    throw new InvalidOperationException($"Delivery {received.Id} reached ineligible wait {received.Wait}.");
                if (received.Id.StartsWith(RetainedPrefix, StringComparison.Ordinal) &&
                    message.Payload != RetainedPayload(int.Parse(received.Id.AsSpan(RetainedPrefix.Length), CultureInfo.InvariantCulture)))
                    throw new InvalidOperationException($"Delivery {received.Id} changed its retained payload.");
                var seen = JsonSerializer.Deserialize<HashSet<string>>(turn.State!)!;
                if (!seen.Add(received.Wait + "/" + received.Id))
                    throw new InvalidOperationException($"Duplicate delivery {received.Id} for {received.Wait}.");
                turn.State = JsonSerializer.Serialize(seen);
                var kept = seen.Count(item => item.StartsWith(Keeping + "/", StringComparison.Ordinal));
                turn.SetHeader($"{kept}:{seen.Count - kept}", turn.Header.Labels);
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) =>
            new([], [], [new(Topic, Keeping, Keep: true), new(Topic, Ordinary, Keep: false)]);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }
}
