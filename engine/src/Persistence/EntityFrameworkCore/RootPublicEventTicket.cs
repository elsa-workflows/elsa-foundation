using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed record RootPublicEventTicket(string Id, InstanceRef Target, string QualifiedKey, string EventId,
    Guid Incarnation, string Occurrence, long? ReceiptUntil)
{
    internal const long Scope = -1;
    private const string Prefix = "root-publication/1/";
    private static readonly TimeSpan AuthoredDeadLetterWindow = TimeSpan.FromHours(1);

    private sealed record Wire(string Key, string EventId, Guid Incarnation, string Occurrence,
        AuthoredPublication? Author, bool Initial, bool PayloadEscaped, string? DeadLetterAuthor = null);

    internal AuthoredPublication? Author { get; init; }
    internal bool Initial { get; init; }
    internal bool DeadLettered { get; init; }
    internal long Sequence { get; init; }
    internal int Attempts { get; init; }
    internal (string? Text, bool Escaped) Payload { get; init; }

    internal static RootPublicEventTicket Authored(EventRow publication, Message issued, long acceptedAt)
    {
        if (!FoundationMetadataLimits.FitsRetainedEventPayload(publication.Payload) || publication.KeepUntil > long.MaxValue - acceptedAt)
            throw new StoreException(Failure.Definite, "The authored Event cannot retain its exact body or deadline.");
        var occurrence = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new[] { "authored", publication.Key, publication.Id }));
        return new(issued.Id, issued.Target, publication.Key, publication.Id, Guid.NewGuid(), occurrence, ReceiptUntil: null)
        {
            Author = new(publication.Tenant!, publication.KeepUntil, acceptedAt), Initial = true,
            Payload = RootAdmissionWire.EncodePayload(publication.Payload)
        };
    }

    internal static RootPublicEventTicket Outside(EventRow publication, Guid incarnation, string occurrence, int partitions, long receiptUntil)
    {
        var id = FoundationEventIdentity.PublishId(publication, incarnation);
        return new(id, InstanceRef.In(InstanceRef.Spread(id, partitions), "publisher"), publication.Key, publication.Id,
            incarnation, occurrence, receiptUntil);
    }

    internal static bool IsStored(long scope, string? kind) => scope == Scope && kind == Kinds.Publish;

    internal static RootPublicEventTicket Decode(MessageEntity row)
    {
        var storedTarget = new InstanceRef(row.Target);
        if (!IsStored(row.InboxScope, row.Kind) || row.Start is not { } header || !header.StartsWith(Prefix, StringComparison.Ordinal) ||
            row.ReplyTo is not null || row.Sender is not null || row.Due != 0 || row.JobGeneration != 0 ||
            row.Partition < 0 || storedTarget.Partition != row.Partition)
            throw BadTicket();
        var wire = DurableKeyJson.Read<Wire>(header[Prefix.Length..]);
        if (wire is not { Key.Length: > 0, EventId.Length: > 0 } || wire.Incarnation == Guid.Empty ||
            !FoundationRootCreator.IsGeneratedReference(wire.Occurrence) ||
            !wire.Initial && (row.Payload is not null || wire.PayloadEscaped) || wire.PayloadEscaped && row.Payload is null)
            throw BadTicket();
        var deadLettered = wire.DeadLetterAuthor is not null;
        var target = deadLettered ? new InstanceRef(wire.DeadLetterAuthor!) : storedTarget;
        if (wire.Author is { } author)
        {
            if (wire.EventId != "~" + row.Id || author.AcceptedAt is not > 0 || author.KeepFor < 0 ||
                !wire.Key.StartsWith(author.Tenant + "_", StringComparison.Ordinal))
                throw BadTicket();
            if (deadLettered
                ? !row.Done || row.Trial != 0 || row.KeepUntil is not > 0 ||
                    storedTarget != Publisher(row.Partition) || target == storedTarget || target.Partition != row.Partition
                : row.KeepUntil is not null)
                throw BadTicket();
        }
        else if (deadLettered || wire.Initial || row.KeepUntil is null || wire.EventId[0] == '~' || target != Publisher(row.Partition) ||
            row.Id != FoundationEventIdentity.PublishId(new(wire.Key, wire.EventId, null, 0), wire.Incarnation))
            throw BadTicket();
        return new(row.Id, target, wire.Key, wire.EventId, wire.Incarnation, wire.Occurrence, row.KeepUntil)
            { Author = wire.Author, Initial = wire.Initial, DeadLettered = deadLettered, Payload = (row.Payload, wire.PayloadEscaped),
                Sequence = row.Seq, Attempts = row.Attempts };
    }

    internal Message ToMessage()
    {
        if (DeadLettered) throw BadTicket();
        return new Message(Id, Target, Kinds.Publish, Sender: Author is null ? null : Target.Id, KeepUntil: ReceiptUntil)
        {
            FoundationPublish = new(QualifiedKey, EventId, Incarnation, Authored: Author),
            SenderCreation = Author is null ? 0 : 1,
            TargetCreation = Author is null ? null : 1
        }.AsIssued().AsKernelTicket();
    }

    private string Header(bool initial, string? deadLetterAuthor = null) => Prefix + DurableKeyJson.Write(
        new Wire(QualifiedKey, EventId, Incarnation, Occurrence, Author, initial, initial && Payload.Escaped, deadLetterAuthor));

    private static InstanceRef Publisher(int partition) => InstanceRef.In(partition, "publisher");

    /// <summary>The message that lets the owner of the target deliver this event.</summary>
    internal StoredMessage NewMessage()
    {
        if (DeadLettered) throw BadTicket();
        return new()
        {
            Id = Id, InboxScope = Scope, Target = Target.Id, Partition = Target.Partition, Kind = Kinds.Publish, Start = Header(Initial),
            Payload = Payload.Text, KeepUntil = ReceiptUntil
        };
    }

    /// <summary>The record of how far this event has been delivered.</summary>
    internal EventDispatchEntity NewDispatch() => new() { Occurrence = Occurrence, Ticket = Id, Target = Target.Id, Partition = Target.Partition };

    internal IQueryable<EventDispatchEntity> PendingDispatch(ActorFoundationDbContext engine) => engine.Set<EventDispatchEntity>()
        .Where(row => row.Occurrence == Occurrence && row.Ticket == Id && row.Target == Target.Id && row.Partition == Target.Partition &&
            row.Status == (int)Contract.PublicationStatus.Pending);

    /// <summary>Marks the ticket as taken by the owner that holds the partition at <paramref name="epoch"/>. False when it already was.</summary>
    internal async Task<bool> ReserveAsync(ActorFoundationDbContext engine, long epoch, CancellationToken token) =>
        await Pending(engine).Where(row => row.Trial != epoch)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Seen, epoch).SetProperty(row => row.Trial, epoch), token) == 1;

    internal async Task<bool> RecordFailureAsync(ActorFoundationDbContext engine, long epoch, CancellationToken token) =>
        await Pending(engine).Where(row => row.Trial == epoch)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Trial, 0).SetProperty(row => row.Attempts, row => row.Attempts + 1), token) == 1;

    /// <summary>Puts the ticket behind all other messages for the next page. The event itself is stored by then, so the ticket no longer carries it.</summary>
    internal async Task<bool> RequeueAsync(KernelDb db, ActorFoundationDbContext engine, long epoch, CancellationToken token)
    {
        // PostgreSQL numbers a new row itself. For SQLite it is numbered here, while the old row still has its number.
        var next = (this with { Initial = false, Payload = default }).NewMessage();
        await EngineDialect.For(db).NumberAsync(engine, [next], token);
        if (await Pending(engine).Where(row => row.Trial == epoch).ExecuteDeleteAsync(token) != 1) return false;
        engine.Add(next);
        await engine.SaveChangesAsync(token);
        return true;
    }

    /// <summary>Settles the ticket. It stays, without content, until a repeated one can no longer arrive.</summary>
    /// <param name="epoch">The epoch at which the owner took the ticket, or null when it gave up on it.</param>
    internal async Task<bool> SettleAsync(ActorFoundationDbContext engine, long? epoch, CancellationToken token)
    {
        var until = ReceiptUntil ?? checked(Author!.AcceptedAt!.Value + Author.KeepFor);
        return await Pending(engine).Where(row => epoch == null || row.Trial == epoch)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true).SetProperty(row => row.Trial, 0).SetProperty(row => row.KeepUntil, until)
                .SetProperty(row => row.Payload, (string?)null).SetProperty(row => row.Start, (string?)null), token) == 1;
    }

    /// <summary>
    /// Gives up on delivering the event. The ticket of a workflow stays for an hour, outside the inbox of that workflow, which can then be deleted.
    /// </summary>
    internal async Task<bool> DeadLetterAsync(KernelDb db, ActorFoundationDbContext engine, bool fromPark, CancellationToken token)
    {
        if (DeadLettered) throw BadTicket();
        if (!Initial && await PendingDispatch(engine)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, (int)Contract.PublicationStatus.DeadLettered), token) != 1)
            return false;
        if (!(Author is null ? await SettleAsync(engine, epoch: null, token) : await PutAsideAsync(db, engine, fromPark, token))) return false;
        await RootEventStarts.DiscardStagedMatchesAsync(engine, Occurrence, token);
        return true;
    }

    private async Task<bool> PutAsideAsync(KernelDb db, ActorFoundationDbContext engine, bool fromPark, CancellationToken token)
    {
        var until = checked(await EngineDialect.For(db).ReadTimeAsync(db, token) + (long)AuthoredDeadLetterWindow.TotalMilliseconds);
        var (publisher, header) = (Publisher(Target.Partition).Id, Header(Initial, Target.Id));
        var row = fromPark ? Stored(engine).Where(row => row.Done && row.KeptBy == (short)ParkKeepReason.Consumed) : Pending(engine);
        return await row.ExecuteUpdateAsync(set => set.SetProperty(row => row.Target, publisher).SetProperty(row => row.Start, header)
            .SetProperty(row => row.Done, true).SetProperty(row => row.Trial, 0).SetProperty(row => row.KeptBy, (short?)null)
            .SetProperty(row => row.KeepUntil, until), token) == 1;
    }

    private IQueryable<StoredMessage> Stored(ActorFoundationDbContext engine) => engine.Set<StoredMessage>()
        .Where(row => row.InboxScope == Scope && row.Id == Id && row.Target == Target.Id && row.Partition == Target.Partition && row.Seq == Sequence &&
            row.Attempts == Attempts && row.Kind == Kinds.Publish);

    private IQueryable<StoredMessage> Pending(ActorFoundationDbContext engine) => Stored(engine).Where(row => !row.Done);

    private static StoreFormatException BadTicket() => new("The durable public Event publication ticket has an invalid shape.");
}
