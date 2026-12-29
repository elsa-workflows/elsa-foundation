using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    private async ValueTask<Committed> CommitRootPublicationAsync(CommitBatch batch, long sentAt, CancellationToken token)
    {
        if (_owner is null || batch.Fenced is not [var fence])
            throw PublicationShape();

        StoreBatchRules.Validate(batch, ownedSets: OwnedSetsAvailable, supportsFoundationParkResolution: true,
            supportsDueBacklog: SupportsDueBacklog);
        var work = RootPublicationCheckpoint.For(fence, batch);
        if (work.Attempt is not { Key: { Scope: RootPublicEventTicket.Scope, Match: null }, Sequence: > 0, Attempts: >= 0 })
            throw PublicationShape();
        var committed = await CommitAsync(batch with { HandOver = false, Trial = [], Turns = [], PublicationReservation = null },
            work, sentAt, token);
        if (committed.Landed && work.Command is FailPublishedEvent { IsLast: false })
            EngineMetrics.Add(EngineMetrics.EventTicketFailures, 1, new("kind", "publish"));
        return committed;
    }

    /// <summary>
    /// One step in the delivery of a published event. Without a <paramref name="Command"/> it reserves the attempt, so that an attempt that
    /// ends the process counts too.
    /// </summary>
    private sealed record RootPublicationCheckpoint(PartitionFence Fence, PublicationAttempt Attempt, string? Target, TurnCommand? Command)
        : QualifiedRootCheckpoint(0)
    {
        private RootPublicEventTicket? _ticket;

        internal static RootPublicationCheckpoint For(PartitionFence fence, CommitBatch batch)
        {
            if (batch.PublicationReservation is { } reserved) return new(fence, reserved, null, null);
            var turn = batch.Turns.Single();
            var attempt = turn.Command is DeliverPublishedEvent deliver ? deliver.Attempt : ((FailPublishedEvent)turn.Command!).Attempt;
            InboxKey[] settled = turn.Command is FailPublishedEvent { IsLast: false } ? [] : [attempt.Key];
            if (turn.Row is not null || turn.Expected is not null || turn.Delete || turn.Journal is not null || turn.Unsubscribe ||
                turn.Subscribed.Count + turn.Unsubscribed.Count + turn.Sent.Count + (turn.Held?.Count ?? 0) != 0 ||
                !turn.Consumed.Concat(turn.Done).SequenceEqual(settled) || StoreBatchRules.AddressPartition(turn.Instance) != fence.Partition)
                throw PublicationShape();
            return new(fence, attempt, turn.Instance, turn.Command);
        }

        [CrossesPartitions(CrossPartitionWork.EventPublication)]
        internal async Task PrepareAsync(EngineDb db, CancellationToken token)
        {
            var source = await db.Messages.AsNoTracking().SingleOrDefaultAsync(message => message.Id == Attempt.Key.Id &&
                message.InboxScope == Attempt.Key.Scope && message.Partition == Fence.Partition && message.Seq == Attempt.Sequence &&
                message.Attempts == Attempt.Attempts && !message.Done, token);
            _ticket = source is null ? null : RootPublicEventTicket.Decode(source);
            if (Target is not null && _ticket is { } ticket && ticket.Target.Id != Target) throw PublicationShape();
            // The key lock precedes the fence, as in authored checkpoint and subscription commits.
            if (_ticket is { } page && Target is not null)
                await EngineDialect.For(db).LockKeysAsync(db, [page.QualifiedKey], token);
        }

        internal override async Task<bool> BindCheckpointAsync(EngineDb db, CancellationToken token)
        {
            if (_ticket is not { } ticket) return false;
            await using var engine = EngineDialect.For(db).Open(db);
            return Command switch
            {
                null => await ticket.ReserveAsync(engine, Fence.Epoch, token),
                DeliverPublishedEvent deliver => await DeliverAsync(db, engine, ticket, deliver.Deadline, token),
                FailPublishedEvent { IsLast: true } => await ticket.DeadLetterAsync(db, engine, fromPark: false, token),
                FailPublishedEvent => await ticket.RecordFailureAsync(engine, Fence.Epoch, token),
                _ => throw PublicationShape()
            };
        }

        private async Task<bool> DeliverAsync(EngineDb db, EngineDbContext engine, RootPublicEventTicket ticket, long deadline, CancellationToken token)
        {
            await RequireWindowAsync();
            var complete = ticket.Initial ? KeepAuthored(engine, ticket) : await DeliverPageAsync(db, engine, ticket, token);
            if (!(complete ? await ticket.SettleAsync(engine, Fence.Epoch, token) : await ticket.RequeueAsync(db, engine, Fence.Epoch, token))) return false;
            await RequireWindowAsync();
            return true;

            async Task RequireWindowAsync()
            {
                if (await EngineDialect.For(db).ReadTimeAsync(db, token) >= deadline)
                    throw new StoreException(Failure.Definite, "The public Event publication page deadline elapsed.");
            }
        }

        /// <summary>Keeps the event of a workflow, which its ticket carried until now. The pages follow, so this is never the last step.</summary>
        private static bool KeepAuthored(EngineDbContext engine, RootPublicEventTicket ticket)
        {
            var author = ticket.Author!;
            var accepted = author.AcceptedAt!.Value;
            RootPublicEventPublications.Add(engine, author.Tenant, ticket.QualifiedKey, ticket.EventId, ticket.Occurrence, ticket.Incarnation, ticket.Occurrence,
                RootAdmissionWire.DecodePayload(ticket.Payload.Text, ticket.Payload.Escaped), accepted, receiptUntil: null, checked(accepted + author.KeepFor));
            engine.Add(ticket.NewDispatch());
            return false;
        }

        /// <summary>Delivers the event to the next workflows: first to those that wait for it, then to those that it starts. True when it reached all.</summary>
        private static async Task<bool> DeliverPageAsync(EngineDb db, EngineDbContext engine, RootPublicEventTicket ticket, CancellationToken token)
        {
            var (dispatch, publication) = await ticket.PendingDispatch(engine)
                .Join(engine.Set<EventPublicationEntity>(), row => row.Occurrence, row => row.Occurrence, (dispatch, publication) => new { dispatch, publication })
                .SingleOrDefaultAsync(token) is { } work ? (work.dispatch, work.publication) : throw PublicationShape();
            if (publication.Key != ticket.QualifiedKey || DurableKeyJson.Read<string>(publication.EventId) != ticket.EventId) throw PublicationShape();
            if (!dispatch.LiveComplete) await EventPages.DeliverAsync(db, engine, publication, dispatch, token);
            else
            {
                if (await RootEventStarts.DispatchStagedPageAsync(engine, publication, outside: ticket.Author is null, token))
                    dispatch.Status = (int)Contract.PublicationStatus.Matched;
                await engine.SaveChangesAsync(token);
            }
            return dispatch.Status == (int)Contract.PublicationStatus.Matched;
        }
    }

    private static StoreException PublicationShape() => new(Failure.Definite,
        "A public Event publication page requires its exact issued ticket, sequence, trial and partition fence.");
}
