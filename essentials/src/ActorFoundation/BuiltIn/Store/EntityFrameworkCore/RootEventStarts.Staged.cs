using System.Text;
using static Kernel.EntityFramework.StartTargetStatements;

namespace Kernel.EntityFramework;

internal static partial class RootEventStarts
{
    internal const string StagedTargets = "FoundationPagedEventStarts";
    internal const string StagedSlotIndex = "IX_FoundationPagedEventStarts_Slot";
    internal const string StagedSlotColumns = """("Tenant", "Slot", "Revision")""";

    internal static string StagedTargetColumns(bool sqlite)
    {
        var (text, number) = Types(sqlite);
        return $"""
            "Occurrence" {text} NOT NULL, "Tenant" {text} NOT NULL, "Key" {text} NOT NULL,
            "Slot" {text} NOT NULL, "Node" {text} NOT NULL, "Revision" {number} NOT NULL CHECK ("Revision" > 0),
            "Authority" {text} NOT NULL, PRIMARY KEY ("Occurrence", "Slot", "Node")
            """;
    }

    // Freeze the authority while accepting the publication. Its body stays in the ticket or publication row
    // until the fenced dispatcher materializes the pending starts in pages.
    internal static async Task<(int Count, long Bytes)> StageMatchesAsync(KernelDb db, string tenant, RootPublicEventTicket ticket,
        int available, long availableBytes, Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var matches = await FindMatchesAsync(db, tenant, ticket.QualifiedKey, available + 1, bind, token);
        var bytes = matches.Sum(match => match.Bytes!.Value);
        if (matches.Count > available || bytes > availableBytes)
        {
            if (ticket.Author is null)
                throw new RootPublicEventStarts.FanoutExceeded("The public Event's protected start authorities exceed the acceptance limit.");
            throw new StoreException(Failure.Definite, "The author's protected start authorities exceed the checkpoint limit.");
        }
        if (matches.Count == 0) return default;
        var written = await StartTargetStatements.For(db).StageMatchesAsync(db, ticket.Occurrence, tenant, ticket.QualifiedKey,
            bind, token);
        if (written != matches.Count) throw SourceChanged();
        return (written, bytes);
    }

    internal static async Task<bool> HasStagedMatchesAsync(KernelDb db, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var status = await StartTargetStatements.For(db).ReadStagedStatusAsync(db, occurrence, bind, token);
        if (!status.SourceReady) throw SourceChanged();
        return status.HasMatches;
    }

    internal static async Task<bool> DispatchStagedPageAsync(KernelDb db, RootPublicEventDispatch.Publication publication, bool outside,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        var statements = StartTargetStatements.For(db);
        var rows = await statements.ReadStagedPageAsync(db, publication.Occurrence, bind, token);
        if (!rows[0].SourceReady) throw SourceChanged();
        if (rows is [{ Slot: null }]) return true;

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
            var size = row.Bytes!.Value + payloadBytes + outsideIdBytes + 256;
            if (matches.Count > 0 && bytes + size > ParkRecoveryCredit.LimitBytes) break;
            matches.Add(row);
            bytes += size;
        }
        var material = new EventRow(publication.Key, eventId, body, publication.KeepUntil)
            { FoundationTenant = publication.Tenant };
        await InsertMatchesAsync(db, material, publication.KeepUntil, matches, packed, bind, token, publication.Occurrence);
        var last = matches[^1];
        var removed = await statements.DeleteStagedPageAsync(db, publication.Occurrence, last.Slot!, last.Node!, bind, token);
        if (removed != matches.Count) throw SourceChanged();
        return matches.Count == rows.Count;
    }

    internal static async Task DiscardStagedMatchesAsync(KernelDb db, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (!await StartTargetStatements.For(db).DiscardStagedAsync(db, occurrence, bind, token)) throw SourceChanged();
    }
}
