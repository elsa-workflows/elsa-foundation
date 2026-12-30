using Elsa.Actors.Durable;
using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;
using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using Db = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.ActorMappings;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;
namespace Elsa.Actors.Persistence.EntityFrameworkCore;
internal sealed class InboxReader(ActorSnapshot snapshot, SnapshotActor workflow, string reference)
{
    internal const string ChildWirePrefix = "!engine-child-";
    internal const long RootSelfScope = -5; // provider storage only; the Worker receives InboxKey.Issued (-1)
    internal const string RootSelfTimerWire = "!foundation-self-timer/1";
    internal const string RootSelfWire = "!foundation-self/1";
    private static class RootPublicEventTicket
    {
        internal const long Scope = -1;
    }

    // A header holds names of limited length. A longer one is damaged, and is not read.
    private const int MaxHeaderBytes = 24 * 1024;

    private IQueryable<StoredMessage> Messages { get; } = snapshot.Engine.Set<StoredMessage>()
        .Where(row => row.Partition == workflow.Partition && row.Target == workflow.Id && row.EventMatch == null);

    /// <summary>The messages from outside that nobody has settled, and those that a parked workflow keeps.</summary>
    internal async Task<RootInboxEntry[]> ReadPageAsync(long after, int limit, CancellationToken token)
    {
        var received = Messages.Where(row => row.InboxScope == InboxKey.OccurrenceScope &&
            (row.Start == null || !row.Start.StartsWith(ChildWirePrefix)));
        var rows = await ReadAsync(received.Where(row => !row.Done), after, limit, token);
        if (workflow.ParkAt is not null) rows = [.. rows, .. await ReadKeptAsync(received, after, limit, token)];
        return [.. First(rows, limit).Select(row =>
        {
            var (id, kind, due) = Describe(row) ?? throw new StoreFormatException("A message in the inbox has no readable header.");
            return new RootInboxEntry(row.Seq, row.Id, id, kind, due, row.Attempts, row.Size, (ParkKeepReason?)row.KeptBy);
        })];
    }

    /// <summary>Every message that a parked workflow keeps.</summary>
    internal async Task<ParkInboxRow[]> ReadKeptPageAsync(long after, int limit, CancellationToken token) =>
        [.. First(await ReadKeptAsync(Messages, after, limit, token), limit).Select(row =>
        {
            var (_, kind, due) = Describe(row) ?? (row.Id, row.Kind, row.Due == 0 ? null : row.Due);
            var shown = (row.InboxScope, kind) switch
            {
                (RootSelfScope, RootSelfTimerWire) => "Timer",
                (RootSelfScope, RootSelfWire) => "Self message",
                (RootPublicEventTicket.Scope, Kinds.Publish) => "Event publication",
                _ => kind
            };
            return new ParkInboxRow(row.Seq, row.Id, row.InboxScope, shown, due, row.Attempts, (ParkKeepReason)row.KeptBy!.Value);
        })];

    // The index on kept messages starts with the reason, so that each reason gives its own page in order.
    private static async Task<IEnumerable<InboxRow>> ReadKeptAsync(IQueryable<StoredMessage> messages, long after, int limit, CancellationToken token)
    {
        var consumed = await ReadAsync(messages.Where(row => row.Done && row.KeptBy == (short)ParkKeepReason.Consumed), after, limit, token);
        var arrived = await ReadAsync(messages.Where(row => row.Done && row.KeptBy == (short)ParkKeepReason.Arrived), after, limit, token);
        return consumed.Concat(arrived);
    }

    private static async Task<IEnumerable<InboxRow>> ReadAsync(IQueryable<StoredMessage> messages, long after, int limit, CancellationToken token) =>
        await messages.Where(row => row.Seq > after).OrderBy(row => row.Seq).Take(limit).Select(InboxRow.Read).ToListAsync(token);

    private static IEnumerable<InboxRow> First(IEnumerable<InboxRow> rows, int limit) => rows.OrderBy(row => row.Seq).Take(limit);

    /// <summary>What the header of a message from outside says about it. Null for every other message.</summary>
    private (string Id, string Kind, long? Due)? Describe(InboxRow row) =>
        DirectRows.IsDirect(row.Header) ? DirectRows.Inspect(row.Header, reference, row.Id, row.Kind, row.Due, row.HasReply)
        : OperatorEnvelope.IsStored(row.Header) ? OperatorRows.Inspect(row.Header, reference, row.Id, row.Kind, row.Due, row.HasReply)
        : null;

    private sealed class InboxRow
    {
        internal static readonly Expression<Func<StoredMessage, InboxRow>> Read = row => new()
        {
            Seq = row.Seq, Id = row.Id, InboxScope = row.InboxScope, Kind = row.Kind, Due = row.Due, Attempts = row.Attempts, KeptBy = row.KeptBy,
            HasReply = row.ReplyTo != null, Header = Db.ByteCount(row.Start!) <= MaxHeaderBytes ? row.Start : null,
            Size = (long)Db.ByteCount(row.Id) + Db.ByteCount(row.Kind) + Db.ByteCount(row.Start ?? "") + Db.ByteCount(row.Payload ?? "")
        };

        public required long Seq { get; init; }
        public required string Id { get; init; }
        public required long InboxScope { get; init; }
        public required string Kind { get; init; }
        public required long Due { get; init; }
        public required int Attempts { get; init; }
        public required short? KeptBy { get; init; }
        public required bool HasReply { get; init; }
        public required string? Header { get; init; }
        public required long Size { get; init; }
    }
}
