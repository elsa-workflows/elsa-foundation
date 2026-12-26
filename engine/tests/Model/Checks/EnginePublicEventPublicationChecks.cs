using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class EngineAuthoredEventChecks
{
    private sealed record StoredPublication(string? Payload, bool PayloadEscaped, long? KeepUntil, long? ReceiptUntil, long Ordinal);

    // What an outside event stores: its receipt, the payload it retains for a later wait, and what cleanup leaves of both.
    internal static async Task<int> RunPublicEventPublicationsAsync(string provider, bool inBatch)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = stop.Token;
        var scope = ContractScopes.Bind(ContractScopes.LongestTenant("public-events"));
        var model = new PublicEventActor();
        const string key = PublicEventActor.Key;
        var directory = Directory.CreateTempSubdirectory("public-event-publications");
        try
        {
            var path = Path.Combine(directory.FullName, "store.db");
            var (open, ingress, reads, owner, _, restart) = await OpenAsync(model, provider, path, inBatch, token);
            await using var owned = owner;
            CheckDirectNullHeaders();
            var target = new Contract.Target.Event(key);
            var options = new Contract.AddOptions(KeepFor: TimeSpan.FromMinutes(10));

            var live = await StartAsync("live-waiter", "one live waiter");
            await SubscribedAsync(key, "live");
            var invalid = await ingress.SendAsync(scope, target, "~reserved", "ignored", "refused", options, token);
            var outside = await ingress.SendAsync(scope, target, "event\0id", Contract.Kinds.Recover, "outside payload", options, token);
            var replay = await ingress.SendAsync(scope, target, "event\0id", "different kind", "retry content", options, token);
            Check(invalid is { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.InvalidEventId } &&
                outside is { Outcome: Contract.AdmissionOutcome.Accepted, Publication.Status: Contract.PublicationStatus.Pending } &&
                outside.Publication is { CorrelationKey: key, EventId: "event\0id" } &&
                replay.Outcome == Contract.AdmissionOutcome.Duplicate && replay.Publication?.Incarnation == outside.Publication.Incarnation,
                "outside send ignores kind, refuses a reserved id and returns the original incarnation and receipt on replay");
            await MatchedAsync(open, token);
            await VerifyDeliveryAsync(live, "one live waiter", "live", "outside payload", "event\0id", key);

            await using (var db = open())
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_event_publication" SET "ReceiptUntil" = 100 WHERE "Tenant" = {scope.Tenant} AND "Key" = {Qualify(key)}
                    """, token);
            var second = await StartAsync("live-waiter", "second live waiter");
            await SubscribedAsync(key, "live");
            var recreated = await ingress.SendAsync(scope, target, "event\0id", "ignored", "second incarnation", options, token);
            Check(recreated is { Outcome: Contract.AdmissionOutcome.Accepted, Publication: not null } &&
                recreated.Publication.Incarnation != outside.Publication!.Incarnation, "an id can be used again once its receipt has expired");
            await MatchedAsync(open, token);
            await VerifyDeliveryAsync(second, "second live waiter", "live", "second incarnation", "event\0id", key);

            await StartAsync("live-waiter", "held live waiter");
            await SubscribedAsync(key, "live");
            var held = await ingress.RequestAsync(scope, target, "held", "ignored", "held payload", null,
                new(null, await ReplyClockAsync(open, token) + 6000), token);
            var heldReplay = await ingress.SendAsync(scope, target, "held", "ignored", "ignored", options, token);
            await using (var db = open())
            {
                var receiptOnly = await db.Database.SqlQuery<bool>($"""
                    SELECT "Payload" IS NULL AND "KeepUntil" IS NULL AND "ReceiptUntil" IS NOT NULL AS "Value"
                    FROM "elsa_engine_event_publication" WHERE "EventId" = {DurableKeyJson.Write("held")}
                    """).SingleAsync(token);
                Check(held is { Status: Contract.ActorStatus.Finished, Error: null } && heldReplay.Outcome == Contract.AdmissionOutcome.Duplicate && receiptOnly,
                    "an event whose sender waits for the answer leaves only a receipt, which refuses the same id later");
            }

            Contract.ActorRef[] recipients = [await StartAsync("fanout-waiter", "one of two"), await StartAsync("fanout-waiter", "other of two")];
            var fanoutKey = Qualify(PublicEventActor.FanoutKey);
            await UntilAsync(async () =>
            {
                await using var db = open();
                return await db.Subscriptions.CountAsync(row => row.Key == fanoutKey, token) == recipients.Length;
            });
            var fanout = ingress.RequestAsync(scope, new Contract.Target.Event(PublicEventActor.FanoutKey), "fanout", "ignored", "fanout payload", null,
                new(null, await ReplyClockAsync(open, token) + 12_000), token).AsTask();
            try
            {
                await UntilAsync(async () => (await Task.WhenAll(recipients.Select(actor => reads.GetAsync(scope, actor, token).AsTask())))
                    .Any(view => view?.Header.Status == Contract.ActorStatus.Finished));
                Check(!fanout.IsCompleted, "a recipient that ends without an answer leaves the request open for the other one");
            }
            finally { model.ReleaseFanout.TrySetResult(); }
            Check(await fanout is { Channel: "fanout", Error: null } answer && answer.Item?.ToString() == "fanout payload",
                "the caller gets the answer of the second recipient");

            var unmatched = new Contract.Target.Event("unmatched");
            var missing = await ingress.RequestAsync(scope, unmatched, "unmatched", Contract.Kinds.Event, "discarded", null,
                new(null, await ReplyClockAsync(open, token) + 6000), token);
            var afterMissing = await ingress.SendAsync(scope, unmatched, "unmatched", "ignored", "accepted later", cancellationToken: token);
            Check(missing.Error == "no waiter" && afterMissing is { Outcome: Contract.AdmissionOutcome.Accepted },
                "an unmatched held Event leaves no publication receipt");

            var keeper = await StartAsync("keeper", "cold subscription actor");
            await UntilAsync(async () => (await reads.GetAsync(scope, keeper, token))?.Header.Status == Contract.ActorStatus.Running);
            await StopOwnerAsync(owner);

            const string quietKey = "quiet";
            var quiet = new Contract.Target.Event(quietKey);
            var quietOptions = new Contract.AddOptions(KeepFor: TimeSpan.FromSeconds(1));
            var unrepresentable = await ingress.SendAsync(scope, quiet, "too-large-after-encoding", "ignored",
                new string('\0', 3 * 1024 * 1024), quietOptions, token);
            Check(unrepresentable is { Outcome: Contract.AdmissionOutcome.Refused, Publication: null },
                "acceptance without a waiter still checks the encoded delivery limit");
            var kept = await ingress.SendAsync(scope, quiet, "retained", "ignored", "kept payload", quietOptions, token);
            Check(kept is { Outcome: Contract.AdmissionOutcome.Accepted, Publication: not null } &&
                await ReadAsync(quietKey) is { Payload: "kept payload" } waiting && waiting.ReceiptUntil > waiting.KeepUntil,
                "an event with no waiter commits a payload and a receipt with their own deadlines while the owner is stopped");

            const string rawKey = "mostly-quotes";
            var raw = new string('"', 9 * 1024 * 1024);
            var rawEvent = await ingress.SendAsync(scope, new Contract.Target.Event(rawKey), rawKey, "ignored", raw, options, token);
            Check(rawEvent.Outcome == Contract.AdmissionOutcome.Accepted && await ReadAsync(rawKey) is { PayloadEscaped: false } text && text.Payload == raw,
                "a payload that is legal text is retained as it is, so 9 MiB of quotes fits the budget");

            const string keeperKey = "retained-for-actor";
            const string coldPayload = "cold kept item\0\ud800";
            var beforeSubscribe = await ingress.SendAsync(scope, new Contract.Target.Event(keeperKey), "before-subscribe", "ignored", coldPayload,
                new(KeepFor: TimeSpan.FromMinutes(1)), token);
            var arm = await ingress.SendAsync(scope, new Contract.Target.Ref(keeper), "arm-keep", "arm-keep", keeperKey,
                cancellationToken: token);
            Check(beforeSubscribe.Outcome == Contract.AdmissionOutcome.Accepted && arm.Outcome == Contract.AdmissionOutcome.Accepted &&
                await ReadAsync(keeperKey) is { PayloadEscaped: true } escaped && escaped.Payload == DurableKeyJson.Write(coldPayload),
                "a NUL and an unpaired surrogate are retained in the reversible envelope");
            await using var successor = await restart(token);
            await VerifyDeliveryAsync(keeper, "cold subscription actor", "kept", coldPayload, "before-subscribe", keeperKey);
            await using (var db = open())
            {
                var consumed = await db.Database.SqlQuery<bool>($"""
                    SELECT count(r."Delivery") = 1 AS "Value"
                    FROM "elsa_engine_event_publication" p
                    JOIN "elsa_engine_event_live_receipt" r ON r."Occurrence" = p."Occurrence"
                    WHERE p."Tenant" = {scope.Tenant} AND p."Key" = {Qualify(keeperKey)}
                    """).SingleAsync(token);
                Check(consumed, "the cold owner matched one retained occurrence to the keeping actor's exact wait");
            }

            await UntilAsync(async () => await ReadAsync(quietKey) is { Payload: null, KeepUntil: null });
            var quietReplay = await ingress.SendAsync(scope, quiet, "retained", "ignored", "ignored", quietOptions, token);
            Check(quietReplay.Outcome == Contract.AdmissionOutcome.Duplicate && quietReplay.Publication?.Incarnation == kept.Publication.Incarnation,
                "cleanup drops the expired payload and preserves the exact replay receipt");
            await using (var db = open())
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE "elsa_engine_event_publication" SET "ReceiptUntil" = 0, "CleanupAt" = 0
                    WHERE "Tenant" = {scope.Tenant} AND "Key" = {Qualify(quietKey)}
                    """, token);
            await UntilAsync(async () => await ReadAsync(quietKey) is null);

            await StopOwnerAsync(successor);
            await CheckPublicationClockAsync();
            await ReinstallAsync();
            var afterReinstall = await ingress.SendAsync(scope, target, "event\0id", "ignored", "ignored", cancellationToken: token);
            Check(afterReinstall.Outcome == Contract.AdmissionOutcome.Duplicate && afterReinstall.Publication?.Incarnation == recreated.Publication.Incarnation,
                "reinstalling a complete public Event store preserves the exact publication receipt");
            return 0;

            async Task CheckPublicationClockAsync()
            {
                await using var db = open();
                await using var transaction = await db.Database.BeginTransactionAsync(token);
                if (provider == "postgres")
                {
                    await EngineDialect.For(db).HoldFormatAsync(db, token);
                    await EngineDialect.For(db).LockKeysAsync(db, [Qualify(key), Qualify(rawKey)], token);
                }
                await using var engine = EngineDialect.For(db).Open(db);
                var previous = await RootPublicEventPublications.FindReplayAsync(engine, scope.Tenant, Qualify(key), "event\0id",
                    FoundationRootCreator.OperationDigest("event\0id"), 50, token);
                Check(previous?.Incarnation == recreated.Publication!.Incarnation, "a clock backstep after id reuse returns the newest receipt");
                var olderPayload = await db.Database.SqlQuery<bool>($"""
                    SELECT "ReceiptUntil" IS NULL AND "KeepUntil" IS NOT NULL AND "Payload" = {"outside payload"} AS "Value"
                    FROM "elsa_engine_event_publication" WHERE "Incarnation" = {outside.Publication!.Incarnation.ToString("N")}
                    """).SingleAsync(token);
                Check(olderPayload, "superseding a receipt leaves its independent retained payload intact");

                // The owner stopped before it matched this one, so it still waits for its match step.
                var pending = new Contract.Target.Event("pending");
                await transaction.RollbackAsync(token);
                await ingress.SendAsync(scope, pending, "pending", "ignored", "pending payload", options, token);
                await using var sweep = await db.Database.BeginTransactionAsync(token);
                if (provider == "postgres")
                {
                    await EngineDialect.For(db).HoldFormatAsync(db, token);
                    await EngineDialect.For(db).LockKeysAsync(db, [Qualify("pending")], token);
                }
                var stored = (await ReadAsync("pending"))!;
                Check(!await RootPublicEventPublications.CleanupAsync(db, [new(Qualify("pending"), stored.Ordinal)],
                    stored.ReceiptUntil!.Value + 1, token), "the sweep keeps an expired publication that is still waiting for its match step");
                await sweep.RollbackAsync(token);
            }

            async Task<StoredPublication?> ReadAsync(string correlationKey)
            {
                await using var db = open();
                return await db.Database.SqlQuery<StoredPublication>($"""
                    SELECT "Payload", "PayloadEscaped", "KeepUntil", "ReceiptUntil", "Ordinal" FROM "elsa_engine_event_publication"
                    WHERE "Tenant" = {scope.Tenant} AND "Key" = {Qualify(correlationKey)}
                    """).SingleOrDefaultAsync(token);
            }

            string Qualify(string correlationKey) => scope.Tenant + "_" + correlationKey;

            async Task StopOwnerAsync(IAsyncDisposable host)
            {
                if (host is RuntimeNode postgresOwner) await postgresOwner.StopAsync(token);
                else await ((SqliteEmbeddedHostedService)host).StopAsync(token);
            }

            Task ReinstallAsync() => provider == "postgres"
                ? ProductStore.PrepareAsync(open, token)
                : new SqliteEmbeddedFoundation(path, "authored-event-owner", model.Type).InstallAsync(token);

            async Task<Contract.ActorRef> StartAsync(string role, string operation)
            {
                var spec = new Contract.StartSpec(model.Type, role, operation);
                var result = await ingress.SendAsync(scope, new Contract.Target.Start(spec), operation, Contract.Kinds.Start,
                    cancellationToken: token);
                return result is { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } actor } ? actor :
                    throw new InvalidOperationException($"Fixture actor start was refused: {result}");
            }

            Task SubscribedAsync(string correlationKey, string wait) => UntilAsync(async () =>
            {
                await using var db = open();
                return await db.Subscriptions.AnyAsync(row => row.Key == scope.Tenant + "_" + correlationKey && row.Wait == wait, token);
            });

            async Task VerifyDeliveryAsync(Contract.ActorRef actor, string input, string wait, string payload, string id, string correlationKey)
            {
                Contract.ActorView? seen = null;
                await UntilAsync(async () =>
                {
                    seen = await reads.GetAsync(scope, actor, token);
                    if (seen?.Park is not null) throw new InvalidOperationException(seen.Header.Fault);
                    return seen?.Header.Status == Contract.ActorStatus.Finished;
                });
                Check(DurableKeyJson.Read<string[]>(seen!.Header.TypeData).SequenceEqual([input, correlationKey, wait, payload, id]),
                    "the waiting actor received the published event");
            }

            async Task UntilAsync(Func<Task<bool>> done)
            {
                while (!await done()) await Task.Delay(20, token);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void CheckDirectNullHeaders()
    {
        var prefixes = new[]
        {
            RootAdmissionWire.DirectPrefix, RootAdmissionWire.AuthoredEventDirectPrefix, RootAdmissionWire.PublicEventDirectPrefix,
            RootAdmissionWire.HeldDirectPrefix, RootAdmissionWire.HeldPublicEventDirectPrefix
        };
        var reference = new string('A', 64);
        foreach (var prefix in prefixes)
        {
            var row = new MessageEntity
            {
                Start = prefix + "null",
                ReplyTo = prefix == RootAdmissionWire.HeldDirectPrefix || prefix == RootAdmissionWire.HeldPublicEventDirectPrefix
                    ? ReplyTo.Of("owner", "request", 100) : null
            };
            try
            {
                _ = DirectRows.Decode(row, reference, replies: true, liveEventWaits: true,
                    authoredEvents: true, publicEvents: true);
                throw new InvalidOperationException("A null stored direct header was accepted.");
            }
            catch (StoreException error) when (error.Failure == Failure.Definite &&
                error.Message.Contains("differs from its admitted identity", StringComparison.Ordinal))
            {
            }
        }
        Check(true, "stored null headers fail definitively across the direct wire families");
    }

    private sealed class PublicEventActor(Action<object?>? observeLiveAmbient = null) : Contract.IActorType
    {
        internal const string Key = "event:Orders";
        internal const string FanoutKey = "fanout";
        private string? _firstRecipient;

        internal TaskCompletionSource ReleaseFanout { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Type => "public-event-probe";
        public bool Withholds(Contract.ActorHeader header) => false;

        public async ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var message in turn.Inbox)
            {
                if (message.Kind == Contract.Kinds.Start)
                {
                    turn.State = message.Payload;
                    if (turn.Header.TypeData == "live-waiter") turn.Subscribe(Key, "live");
                    if (turn.Header.TypeData == "fanout-waiter") turn.Subscribe(FanoutKey, "live");
                }
                if (message.Kind == "arm-keep") turn.Subscribe(message.Payload!, "kept", keep: true);
                if (message.Event is { } published)
                {
                    if (turn.Header.TypeData == "live-waiter") observeLiveAmbient?.Invoke(turn.Ambient);
                    if (published.Key == FanoutKey && (Interlocked.CompareExchange(ref _firstRecipient, turn.Header.Ref.Id, null) ?? turn.Header.Ref.Id) != turn.Header.Ref.Id)
                    {
                        await ReleaseFanout.Task.WaitAsync(cancellationToken);
                        turn.Emit("fanout", message.Payload);
                    }
                    turn.SetHeader(DurableKeyJson.Write(new[] { turn.State, published.Key, published.Wait, message.Payload, published.Id }),
                        turn.Header.Labels);
                    turn.End(Contract.ActorStatus.Finished);
                }
            }
        }

        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
    }
}
