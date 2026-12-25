using Kernel.Foundation.Hosting;
using System.Text;
using static Kernel.EntityFramework.StartTargetStatements;

namespace Kernel.EntityFramework;

internal static partial class RootEventStarts
{
    internal sealed class FanoutExceeded(string message) : StoreException(Failure.Definite, message);

    // Freeze the authority while accepting the publication. Its body stays in the ticket or publication row
    // until the fenced dispatcher materializes the pending starts in pages.
    internal static async Task<(int Count, long Bytes)> StageMatchesAsync(KernelDb db, string tenant, RootPublicEventTicket ticket,
        int available, long availableBytes, CancellationToken token)
    {
        var matches = await FindMatchesAsync(db, tenant, ticket.QualifiedKey, available + 1, token);
        var bytes = matches.Sum(match => match.Bytes);
        if (matches.Count > available || bytes > availableBytes)
        {
            if (ticket.Author is null)
                throw new FanoutExceeded("The public Event's protected start authorities exceed the acceptance limit.");
            throw new StoreException(Failure.Definite, "The author's protected start authorities exceed the checkpoint limit.");
        }
        if (matches.Count == 0) return default;
        var written = await StartTargetStatements.For(db).StageMatchesAsync(db, ticket.Occurrence, tenant, ticket.QualifiedKey, token);
        if (written != matches.Count) throw RowsChanged();
        return (written, bytes);
    }

    internal static Task<bool> HasStagedMatchesAsync(KernelDb db, string occurrence, CancellationToken token) =>
        StartTargetStatements.For(db).HasStagedMatchesAsync(db, occurrence, token);

    internal static async Task<bool> DispatchStagedPageAsync(KernelDb db, RootPublicEventDispatch.Publication publication, bool outside, CancellationToken token)
    {
        RequireTransaction(db);
        var statements = StartTargetStatements.For(db);
        var rows = await statements.ReadStagedPageAsync(db, publication.Occurrence, token);
        if (rows.Count == 0) return true;

        var body = RootAdmissionWire.DecodePayload(publication.Payload.Text, publication.Payload.Escaped);
        var packed = PackPayload(body);
        var payloadBytes = packed is null ? 0 : Encoding.UTF8.GetByteCount(packed);
        // External Event IDs are opaque and can contain NUL. Keep the existing durable key encoding
        // inside the reserved target ID field so both relational providers store the same bytes.
        var eventId = outside ? OutsideEventIdPrefix + DurableKeyJson.Write(new[] { publication.Occurrence, publication.EventId })
            : publication.EventId;
        var outsideIdBytes = outside ? Encoding.UTF8.GetByteCount(eventId) : 0;
        var bytes = 0L;
        var matches = new List<MatchRow>(rows.Count);
        foreach (var row in rows.Take(InMemoryStore.ParkPageLimit))
        {
            var size = row.Bytes + payloadBytes + outsideIdBytes + 256;
            if (matches.Count > 0 && bytes + size > ParkRecoveryCredit.LimitBytes) break;
            matches.Add(row);
            bytes += size;
        }
        var material = new EventRow(publication.Key, eventId, body, publication.KeepUntil)
            { Tenant = publication.Tenant };
        await InsertMatchesAsync(db, material, publication.KeepUntil, matches, packed, publication.Occurrence, token);
        var last = matches[^1];
        var removed = await statements.DeleteStagedPageAsync(db, publication.Occurrence, last.Slot, last.Node, token);
        if (removed != matches.Count) throw RowsChanged();
        return matches.Count == rows.Count;
    }

    internal static Task DiscardStagedMatchesAsync(KernelDb db, string occurrence, CancellationToken token) =>
        StartTargetStatements.For(db).DiscardStagedAsync(db, occurrence, token);
}
