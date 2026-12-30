using System.Text.Json;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using EventPublicationEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.EventPublicationEntity;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static partial class EngineAuthoredEventChecks
{
    internal static async Task<int> RunPagedEventPublicationAsync(string provider, bool physicalPages = false, bool authored = false, bool parkPublication = false,
        bool replaceOwner = false)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = timeout.Token;
        var scope = ContractScopes.Bind("paged-events");
        var model = new PagedEventActor();
        var directory = Directory.CreateTempSubdirectory("paged-event-publication");
        try
        {
            var path = Path.Combine(directory.FullName, "store.db");
            var (open, ingress, reads, owner, events, restart) = await OpenAsync(model, provider,
                path, token, eventStarts: authored,
                authorizeOperator: parkPublication ? (_, _, _) => true : null);
            await using var initialOwner = owner;
            var actors = new List<ActorCore.ActorRef>();
            for (var index = 0; index < 3; index++)
            {
                var id = $"waiter-{index}";
                var start = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(model.Type, "waiter", id)),
                    id, ActorCore.Kinds.Start, cancellationToken: token);
                if (start is not { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: { } actor })
                    throw new InvalidOperationException($"The recipient did not start ({start.Outcome}, {start.Reason}).");
                actors.Add(actor);
            }
            await UntilAsync(async () =>
            {
                await using var db = open();
                return await db.Subscriptions.CountAsync(row => row.Key == scope.Tenant + "_" + PagedEventActor.Key, token) == actors.Count;
            });
            if (events is not null)
            {
                for (var index = 0; index < 2; index++)
                {
                    var id = $"protected-{index}";
                    var registration = new EventStartRegistration("start", PagedEventActor.Key, id, "source-" + id,
                        "artifact-" + id, "exact-selection-" + id, new(model.Type, id));
                    Check(await events.For(scope).ApplyAsync(id, 1, [registration], token) == EventRegistrationResult.Applied,
                        "the exact authored start authority was registered before publishing");
                }
            }
            ActorCore.ActorRef? parkedAuthor = null;
            if (parkPublication)
            {
                var acceptedAuthor = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(model.Type, "park-author")),
                    "park-author", ActorCore.Kinds.Start, cancellationToken: token);
                parkedAuthor = acceptedAuthor.Actor ?? throw new InvalidOperationException("The Park author was refused.");
                await UntilAsync(async () => (await reads.GetAsync(scope, parkedAuthor.Value, token))?.Header.Status == ActorCore.ActorStatus.Running);
            }
            await initialOwner.DisposeAsync();

            var target = new ActorCore.Target.Event(PagedEventActor.Key);
            var publicationId = "large-publication";
            if (physicalPages)
            {
                await VerifyPhysicalEventPagesAsync(open, scope.Tenant, publicationId, token);
                await using var restarted = await restart(token);
                await UntilAsync(DeliveredAsync);
                Check(true, "the fresh hosted owner consumed exactly the physical page deliveries");
                return 0;
            }

            if (parkedAuthor is { } author)
            {
                (publicationId, var cursor) = await SeedExhaustedPublicationAsync(open, scope.Tenant, author, token);
                await using var successor = await restart(token);
                ActorCore.ActorView? parked = null;
                await UntilAsync(async () =>
                {
                    if (successor is SqliteEmbeddedHostedService { LastError: { } fault })
                        throw new InvalidOperationException("The SQLite publication owner reported a fault.", fault);
                    parked = await reads.GetAsync(scope, author, token);
                    return parked?.Park is not null;
                });
                await using (var db = open())
                {
                    var kept = await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS (SELECT 1 FROM "elsa_engine_event_dispatch" d
                            JOIN "elsa_engine_event_publication" p ON p."Occurrence" = d."Occurrence"
                            JOIN "elsa_engine_message" m ON m."Id" = d."Ticket" AND m."Target" = d."Target"
                            WHERE p."Tenant" = {scope.Tenant} AND p."EventId" = {DurableKeyJson.Write(publicationId)}
                                AND d."Status" = 0 AND d."LiveThroughActor" = {cursor.Instance} AND d."LiveThroughWait" = {cursor.Wait}
                                AND m."Done" AND m."KeptBy" = {(short)ParkKeepReason.Consumed}) AS "Value"
                        """).SingleAsync(token);
                    Check(kept, "the exhausted owner parks its author and keeps the original pending ticket and cursor");
                }
                var selection = parked!.Selection;
                var parkInbox = (ActorCore.IActorParkInboxReads)reads;
                var keptInbox = await parkInbox.ReadParkInboxAsync(scope, author, selection, cancellationToken: token);
                Check(keptInbox?.Items is [{ Kind: "Event publication", State: ActorCore.DeliveryState.Consumed, Attempts: 3 }],
                    "the exact Park inbox identifies the kept Event publication and its exhausted attempt count");
                var recover = JsonSerializer.Serialize(new ActorCore.OperatorCommand(selection, ExpectedTarget: author));
                var received = await ingress.SendAsync(scope, new ActorCore.Target.Ref(author), "recover-publication",
                    ActorCore.Kinds.Recover, recover, cancellationToken: token);
                Check(received.Outcome == ActorCore.AdmissionOutcome.Accepted, "the author accepts its exact Park selection");
                await UntilAsync(DeliveredAsync);
                await using var completed = open();
                var deliveryCount = await completed.Database.SqlQuery<int>($"""
                    SELECT CAST(count(*) AS integer) AS "Value" FROM "elsa_engine_event_live_receipt" r
                    JOIN "elsa_engine_event_publication" p ON p."Occurrence" = r."Occurrence"
                    JOIN "elsa_engine_event_dispatch" d ON d."Occurrence" = p."Occurrence"
                    WHERE p."Tenant" = {scope.Tenant} AND p."EventId" = {DurableKeyJson.Write(publicationId)} AND d."Status" = 1
                    """).SingleAsync(token);
                Check(deliveryCount == actors.Count && (await reads.GetAsync(scope, author, token))?.Park is null,
                    "Recover resumes the saved publication after the committed page and settles every wait once");
                return 0;
            }

            if (authored)
            {
                var queued = await ingress.SendAsync(scope, new ActorCore.Target.Start(new(model.Type, "publisher")),
                    "publisher", ActorCore.Kinds.Start, cancellationToken: token);
                if (queued is not { Outcome: ActorCore.AdmissionOutcome.Accepted, Actor: { } publisher })
                    throw new InvalidOperationException("The authored publisher was refused.");
                await using var restarted = await restart(token);
                await UntilAsync(async () =>
                {
                    if (restarted is SqliteEmbeddedHostedService { LastError: { } fault })
                        throw new InvalidOperationException("The SQLite publication owner reported a fault.", fault);
                    var view = await reads.GetAsync(scope, publisher, token);
                    if (view?.Park is not null) throw new InvalidOperationException(view.Header.Fault);
                    if (view?.Header.Status != ActorCore.ActorStatus.Finished) return false;
                    publicationId = view.Header.TypeData;
                    return true;
                });
                Check(publicationId.StartsWith('~'), "the committed actor turn issued its own reserved Event identity");
                await UntilAsync(DeliveredAsync);
                await UntilAsync(async () =>
                {
                    await using var db = open();
                    return await db.Database.SqlQuery<int>($"""
                        SELECT d."Status" AS "Value" FROM "elsa_engine_event_dispatch" d
                        JOIN "elsa_engine_event_publication" p ON p."Occurrence" = d."Occurrence"
                        WHERE p."Tenant" = {scope.Tenant} AND p."EventId" = {DurableKeyJson.Write(publicationId)} AND p."ReceiptUntil" IS NULL
                        """).SingleAsync(token) == (int)ActorCore.PublicationStatus.Matched;
                });
                var protectedStarts = await events!.For(scope).ListPendingAsync(token);
                Check(protectedStarts.Count == 2 && protectedStarts.All(hit => hit.EventId == publicationId &&
                    hit.Registration.ActivationId == hit.Slot && hit.Registration.SourceReferenceId == "source-" + hit.Slot &&
                    hit.Payload == PagedEventActor.Payload),
                    "the authored pager reached live waits and captured both exact protected starts");
                return 0;
            }

            var options = new ActorCore.AddOptions(KeepFor: TimeSpan.FromMinutes(5));
            var accepted = await ingress.SendAsync(scope, target, publicationId, "ignored", PagedEventActor.Payload, options, token);
            Check(accepted is { Outcome: ActorCore.AdmissionOutcome.Accepted, Publication.Status: ActorCore.PublicationStatus.Pending },
                $"a one-way event with a payload above the page budget is durably accepted while its owner is stopped ({accepted.Outcome}, {accepted.Reason})");
            var replay = await ingress.SendAsync(scope, target, publicationId, "also ignored", "replacement", options, token);
            Check(replay.Outcome == ActorCore.AdmissionOutcome.Duplicate && replay.Publication == accepted.Publication,
                "a duplicate before matching sees the original pending publication");

            var interrupted = replaceOwner
                ? await InterruptPagedEventOwnerAsync(provider, path, open, scope.Tenant, publicationId, token)
                : null;
            await using var resumed = await restart(token);
            await UntilAsync(async () =>
            {
                if (resumed is SqliteEmbeddedHostedService { LastError: { } fault })
                    throw new InvalidOperationException("The SQLite publication owner reported a fault.", fault);
                return await DeliveredAsync();
            });
            if (interrupted is not null)
                await VerifyPagedEventOwnerReplacementAsync(open, scope.Tenant, publicationId, interrupted, actors.Count, token);
            var settled = await ingress.SendAsync(scope, target, publicationId, "ignored", null, options, token);
            Check(settled is { Outcome: ActorCore.AdmissionOutcome.Duplicate, Publication.Status: ActorCore.PublicationStatus.Matched } &&
                settled.Publication.Incarnation == accepted.Publication!.Incarnation,
                "every large delivery lands and the durable receipt settles with its original incarnation");
            return 0;

            async Task<bool> DeliveredAsync()
            {
                foreach (var actor in actors)
                {
                    var view = await reads.GetAsync(scope, actor, token);
                    if (view?.Park is not null) throw new InvalidOperationException(view.Header.Fault);
                    if (view?.Header.Status != ActorCore.ActorStatus.Finished) return false;
                    if (view.Header.TypeData != publicationId) throw new InvalidOperationException("The recipient saw a different publication.");
                }
                return true;
            }
        }
        finally { directory.Delete(recursive: true); }

        async Task UntilAsync(Func<Task<bool>> predicate)
        {
            while (!await predicate()) await Task.Delay(20, token);
        }
    }

    private static async Task VerifyPhysicalEventPagesAsync(Func<EngineDb> open, string tenant, string eventId, CancellationToken token)
    {
        var qualified = tenant + "_" + PagedEventActor.Key;
        var occurrence = FoundationRootCreator.OperationDigest(eventId);
        var now = HostClock.Now;
        var keepUntil = now + (long)TimeSpan.FromMinutes(5).TotalMilliseconds;
        var published = new NewEvent(tenant, qualified, eventId, Guid.NewGuid(), occurrence, PagedEventActor.Payload, now, keepUntil, keepUntil);
        var publisher = Elsa.Actors.Addressing.InstanceRef.In(0, "publisher");
        var ticket = RootPublicEventTicket.Outside(published, publisher);
        const long trialEpoch = 11;
        await new DeliveryStore(open).RunAsync(async (store, ct) =>
        {
            await new DeliveryTransaction(store).KeepEventAsync(published, publisher, starts: false, ct);
            return true;
        }, token);
        RootPublicEventTicket decoded;
        await using (var db = open())
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            await LockAsync(db);
            await using var engine = EngineDialect.For(db).Open(db);
            decoded = RootPublicEventTicket.Decode(await ReadTicketAsync(db));
            Check(decoded == ticket with { Sequence = decoded.Sequence } && decoded.ToMessage().HasFencedEventStep,
                "the physical public ticket decodes as exact fenced work");
            Check(await decoded.ReserveAsync(engine, trialEpoch, token) && await decoded.RecordFailureAsync(engine, trialEpoch, token) &&
                !await decoded.RecordFailureAsync(engine, trialEpoch, token),
                "charging a definitively failed trial clears its reservation exactly once");
            await tx.CommitAsync(token);
        }
        await using (var db = open())
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            await LockAsync(db);
            await using var engine = EngineDialect.For(db).Open(db);
            var last = RootPublicEventTicket.Decode(await ReadTicketAsync(db));
            Check(await last.ReserveAsync(engine, trialEpoch, token) && await last.RequeueAsync(db, engine, trialEpoch, token) &&
                (await ReadTicketAsync(db)).Seq > last.Sequence, "a ticket that is the last message gets a new sequence too");
        }
        var rolledBack = await PageAsync(commit: false);
        Check(await CountDeliveriesAsync() == 0, "rolling back a physical page leaves no split delivery");
        var first = await PageAsync();
        Check(first == rolledBack && first is { Complete: false, Through: not null } && await CountDeliveriesAsync() == 1,
            "rollback preserved the initial cursor and the first commit wrote one oversized delivery");
        await using (var db = open())
        {
            await using var tx = await db.Database.BeginTransactionAsync(token);
            await LockAsync(db);
            await using var engine = EngineDialect.For(db).Open(db);
            var successor = await ReadTicketAsync(db);
            Check(successor.Seq > decoded.Sequence && successor.Attempts == 0 && successor.Seen == 0 && successor.Trial == 0 &&
                !await decoded.ReserveAsync(engine, trialEpoch, token),
                "a same-key successor has a new sequence and an old reservation cannot claim it");
            Check(!await (decoded with { Id = "another-ticket" }).PendingDispatch(engine).AnyAsync(token),
                "the same occurrence cannot give a different ticket the pending dispatch");
            Check(!await decoded.DeadLetterAsync(db, engine, fromPark: false, token) &&
                !await decoded.PendingDispatch(engine).AnyAsync(token) && !(await ReadTicketAsync(db)).Done,
                "a stale sequence refuses settlement after the dispatch update and leaves the successor pending");
            await tx.RollbackAsync(token);
        }
        Check(await PageAsync(replay: true) == first && await CountDeliveriesAsync() == 1,
            "a page that starts again from an obsolete cursor does not enqueue an occurrence twice");
        var second = await PageAsync();
        Check(second is { Complete: false, Through: not null } && second.Through != first.Through && await CountDeliveriesAsync() == 2,
            "the physical keyset seek resumes at the next waiter and stops at the byte allowance");
        var third = await PageAsync();
        Check(third is { Complete: true, Through: not null } && third.Through != second.Through && await CountDeliveriesAsync() == 3,
            "the short final physical page lands one oversized delivery and proves exhaustion");
        await using (var db = open())
        {
            var status = await db.Database.SqlQuery<int>($"""
                SELECT "Status" AS "Value" FROM "elsa_engine_event_dispatch" WHERE "Occurrence" = {occurrence}
                """).SingleAsync(token);
            Check(status == (int)ActorCore.PublicationStatus.Matched && (await ReadTicketAsync(db)).Done,
                "the publication records Matched and settles its ticket with the final delivery");
        }

        async Task<(SubscriptionPosition? Through, bool Complete)> PageAsync(bool commit = true, bool replay = false)
        {
            await using var db = open();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            await LockAsync(db);
            await using var engine = EngineDialect.For(db).Open(db);
            var current = RootPublicEventTicket.Decode(await ReadTicketAsync(db));
            if (!await current.ReserveAsync(engine, trialEpoch, token))
                throw new InvalidOperationException("The pending ticket could not reserve the page.");
            var dispatch = await current.PendingDispatch(engine).SingleAsync(token);
            if (replay) (dispatch.LiveThroughActor, dispatch.LiveThroughWait) = (null, null);
            var publication = await engine.Set<EventPublicationEntity>().SingleAsync(row => row.Occurrence == occurrence, token);
            await EventPages.DeliverAsync(db, engine, publication, dispatch, token);
            if (!(dispatch.LiveComplete ? await current.SettleAsync(engine, trialEpoch, token) : await current.RequeueAsync(db, engine, trialEpoch, token)))
                throw new InvalidOperationException("The reserved ticket could not move with the page.");
            if (commit) await tx.CommitAsync(token);
            return (dispatch.LiveThroughActor is { } actor ? new(actor, dispatch.LiveThroughWait!) : null, dispatch.LiveComplete);
        }

        Task<MessageEntity> ReadTicketAsync(EngineDb db) => db.Messages.AsNoTracking()
            .SingleAsync(message => message.Id == ticket.Id && message.InboxScope == RootPublicEventTicket.Scope, token);

        async Task LockAsync(EngineDb db)
        {
            if (!db.Database.IsNpgsql()) return;
            await EngineDialect.For(db).HoldFormatAsync(db, token);
            await EngineDialect.For(db).LockKeysAsync(db, [qualified], token);
        }

        async Task<int> CountDeliveriesAsync()
        {
            await using var db = open();
            return await db.Messages.CountAsync(message => message.Kind == Kinds.Event, token);
        }
    }

    private static async Task<(string EventId, SubscriptionPosition Cursor)> SeedExhaustedPublicationAsync(
        Func<EngineDb> open, string tenant, ActorCore.ActorRef author, CancellationToken token)
    {
        // Seed one already committed page and an exhausted next trial. The actual hosted owner must Park and Recover this state.
        await using var db = open();
        var address = await db.Database.SqlQuery<string>($"""
            SELECT "Actor" AS "Value" FROM "elsa_engine_root" WHERE "Tenant" = {tenant} AND "Reference" = {author.Id} AND "Creation" = 1
            """).SingleAsync(token);
        var target = new Elsa.Actors.Addressing.InstanceRef(address);
        var key = tenant + "_" + PagedEventActor.Key;
        var issued = "fixture-publication-" + Guid.NewGuid().ToString("N");
        var material = new EventRow(key, "~" + issued, PagedEventActor.Payload, (long)TimeSpan.FromMinutes(5).TotalMilliseconds)
            { Tenant = tenant };
        var now = HostClock.Now;
        var until = now + material.KeepUntil;
        var ticket = RootPublicEventTicket.Authored(material, new(issued, target, Kinds.Publish), now)
            with { Initial = false, Payload = default };
        await using var tx = await db.Database.BeginTransactionAsync(token);
        if (db.Database.IsNpgsql())
        {
            await EngineDialect.For(db).HoldFormatAsync(db, token);
            await EngineDialect.For(db).LockKeysAsync(db, [key], token);
        }
        await using var engine = EngineDialect.For(db).Open(db);
        var publication = RootPublicEventPublications.Add(engine, tenant, key, material.Id, ticket.Occurrence, ticket.Incarnation, ticket.Occurrence,
            material.Payload, now, receiptUntil: null, until);
        var dispatch = engine.Add(ticket.NewDispatch()).Entity;
        await DeliveryStore.SendAsync(db, engine, [ticket.NewMessage()], token);
        await EventPages.DeliverAsync(db, engine, publication, dispatch, token);
        if (dispatch is not { LiveThroughActor: { } actor, LiveThroughWait: { } wait, LiveComplete: false })
            throw new InvalidOperationException("Fixture could not preserve the first committed page.");
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_message" SET "Attempts" = 3 WHERE "Id" = {ticket.Id} AND "InboxScope" = {RootPublicEventTicket.Scope}
            """, token) != 1) throw new InvalidOperationException("Fixture could not exhaust the exact next ticket.");
        await tx.CommitAsync(token);
        return (material.Id, new(actor, wait));
    }

    private sealed class PagedEventActor : ActorCore.IActorType
    {
        internal const string Key = "event:wide";
        internal static string Payload { get; } = new('"', 9 * 1024 * 1024);
        public string Type => "paged-event-probe";
        public bool Withholds(ActorCore.ActorHeader header) => false;

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken)
        {
            foreach (var message in turn.Inbox)
            {
                if (message.Kind == ActorCore.Kinds.Start)
                {
                    if (turn.Header.TypeData == "publisher")
                    {
                        var eventId = turn.Publish(Key, Payload, TimeSpan.FromMinutes(5));
                        turn.SetHeader(eventId, turn.Header.Labels);
                        turn.End(ActorCore.ActorStatus.Finished);
                    }
                    else if (turn.Header.TypeData == "waiter") turn.Subscribe(Key, "wide-wait");
                }
                if (message.Event is not { } published) continue;
                if (published.Key != Key || published.Wait != "wide-wait" || message.Payload != Payload)
                    throw new InvalidOperationException("The event did not preserve the wait and payload.");
                turn.SetHeader(published.Id, turn.Header.Labels);
                turn.End(ActorCore.ActorStatus.Finished);
            }
            return ValueTask.CompletedTask;
        }

        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }
}
