using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Exercises the stored ticket using the same codec and fenced writes as the owner.</summary>
public sealed class EventTicket
{
    private readonly RootPublicEventTicket _ticket;

    private EventTicket(RootPublicEventTicket ticket) => (_ticket, Info) = (ticket, ticket.Info);

    public const long Scope = RootPublicEventTicket.Scope;
    public PublicationInfo Info { get; }
    public long Sequence => _ticket.Sequence;

    public static EventTicket Decode(MessageEntity row) => new(RootPublicEventTicket.Decode(row));

    public static EventTicket Authored(string tenant, EventRow publication, Message issued, long acceptedAt, bool initial = true)
    {
        var ticket = RootPublicEventTicket.Authored(publication with { Tenant = tenant }, issued, acceptedAt);
        return new(initial ? ticket : ticket with { Initial = false, Payload = default });
    }

    public bool MatchesOutside(PublicationInfo expected, long receiptUntil) =>
        _ticket == new RootPublicEventTicket(expected.Id, expected.Target, expected.QualifiedKey, expected.EventId,
            expected.Incarnation, expected.Occurrence, receiptUntil) { Sequence = _ticket.Sequence } && _ticket.ToMessage().HasFencedEventStep;

    public bool MatchesDeadLetter(MessageEntity stored, int attempts) =>
        RootPublicEventTicket.Decode(stored) == _ticket with
        {
            ReceiptUntil = stored.KeepUntil, DeadLettered = true, Sequence = stored.Seq, Attempts = attempts
        };

    public Task SendAsync(ActorDb db, DbContext engine, CancellationToken token) =>
        TargetTransaction.SendAsync(db, engine, [_ticket.NewMessage()], token);

    public Task<bool> ReserveAsync(DbContext engine, long epoch, CancellationToken token) =>
        _ticket.ReserveAsync(engine, epoch, token);

    public Task<bool> RecordFailureAsync(DbContext engine, long epoch, CancellationToken token) =>
        _ticket.RecordFailureAsync(engine, epoch, token);

    public Task<bool> RequeueAsync(ActorDb db, DbContext engine, long epoch, CancellationToken token) =>
        _ticket.RequeueAsync(db, engine, epoch, token);

    public Task<bool> SettleAsync(DbContext engine, long epoch, CancellationToken token) =>
        _ticket.SettleAsync(engine, epoch, token);

    public Task<bool> DeadLetterAsync(ActorDb db, DbContext engine, bool fromPark, CancellationToken token) =>
        _ticket.DeadLetterAsync(db, engine, fromPark, token);

    public static async Task LockAsync(ActorDb db, string key, CancellationToken token)
    {
        if (!db.Database.IsNpgsql()) return;
        var dialect = EngineDialect.For(db);
        await dialect.HoldFormatAsync(db, token);
        await dialect.LockKeysAsync(db, [key], token);
    }
}
