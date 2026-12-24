using Kernel.Durable;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal static class RootPublicEventLiveWaits
{
    internal const string Table = "FoundationPublicEventLiveWaits";
    internal const string CatchUpIndex = "IX_FoundationPublicEventLiveWaits_CatchUp";
    internal const string CatchUpColumns = """("Tenant","Key","Instance","Wait") WHERE "CatchAfter" < "CatchThrough" """;
    internal const string Receipts = "FoundationPublicEventLiveReceipts";

    internal static string Columns(bool sqlite)
    {
        var text = TextType(sqlite);
        var number = sqlite ? "INTEGER" : "bigint";
        return $"""
            "Tenant" {text} NOT NULL, "Key" {text} NOT NULL, "Instance" {text} NOT NULL, "Wait" {text} NOT NULL,
            "Registration" {text} NOT NULL,
            "RetainFrom" {number} NOT NULL, "CatchAfter" {number} NOT NULL,
            "CatchThrough" {number} NOT NULL CHECK ("CatchAfter" <= "CatchThrough"),
            PRIMARY KEY ("Key", "Instance", "Wait"),
            FOREIGN KEY ("Key", "Instance", "Wait") REFERENCES "Subscriptions" ("Key", "Instance", "Wait") ON DELETE CASCADE
            """;
    }

    internal static string ReceiptColumns(bool sqlite)
    {
        var text = TextType(sqlite);
        return $"""
            "Occurrence" {text} NOT NULL REFERENCES "FoundationPublicEventPublications" ("Occurrence") ON DELETE CASCADE,
            "Delivery" {text} NOT NULL,
            PRIMARY KEY ("Occurrence", "Delivery")
            """;
    }

    private static string TextType(bool sqlite) => sqlite ? "TEXT COLLATE BINARY" : """text COLLATE "C" """;

    internal sealed record Candidate(bool SourceReady, string? Tenant, string? Key, string? Actor, string? Wait, string? Registration);

    // Ordinary waits use insert-if-absent. A second Subscribe cannot upgrade a wait that was already present.
    internal static async Task<SubscriptionRow[]> NewAsync(KernelDb db, SubscriptionRow[] proposed,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var packed = Json.Write(proposed.Select((wait, index) => new { wait.Key, wait.Instance, wait.Wait, index }));
        var rows = await LiveWaitStatements.For(db).FindAbsentAsync(db, packed, bind, token);
        if (!rows[0].SourceReady) throw SourceChanged();
        return rows[0].Index is null ? [] : rows.Select(row => proposed[row.Index!.Value]).ToArray();
    }

    internal static async Task CaptureAsync(KernelDb db, IReadOnlyList<SubscriptionRow> waits, long now,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        foreach (var group in waits.GroupBy(w => w.FoundationTenant!).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var retainedFrom = await RootPublicEventPublications.RetentionThresholdAsync(db, group.Key, now, bind, token);
            // Record the key's high-water ordinal by index. The owner applies eligibility in its later bounded catch-up steps.
            var packed = Json.Write(group.Select(w => new { w.Key, w.Instance, w.Wait, registration = Guid.NewGuid().ToString("N") }));
            if (await LiveWaitStatements.For(db).InsertCursorsAsync(db, group.Key, packed, retainedFrom, bind, token) != group.Count())
                throw SourceChanged();
        }
    }

    internal static async Task<Candidate?> FindAsync(KernelDb db, Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var candidate = await LiveWaitStatements.For(db).FindCatchUpAsync(db, bind, token);
        if (!candidate.SourceReady) throw SourceChanged();
        return candidate.Registration is null ? null : candidate;
    }

    internal static async Task<bool> CatchUpAsync(KernelDb db, Candidate candidate, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        var statements = LiveWaitStatements.For(db);
        var position = await statements.ReadPositionAsync(db, candidate, bind, token);
        if (!position.SourceReady) throw SourceChanged();
        if (position.Reference is null)
        {
            // An inactive wait has no coverage. Drop the cursor if a lifecycle operation left its base row behind.
            return await statements.DeleteCursorAsync(db, candidate, bind, token) == 1;
        }

        var publication = await statements.ReadPublicationAsync(db, candidate, position, bind, token);
        if (!publication.SourceReady) throw SourceChanged();
        if (publication.Occurrence is { } occurrence)
        {
            var id = DurableKeyJson.Read<string>(publication.EventId!);
            var delivery = PublicEventOccurrence(position.Reference, occurrence, id, candidate.Wait!);
            var skipped = await EfStore.ReadSkippedParkEventWaitsAsync(db, candidate.Key!, id, [position.Reference], token);
            if (!skipped.Contains((position.Reference, candidate.Wait!)) &&
                await RememberAsync(db, occurrence, delivery, bind, token))
            {
                var payload = DecodePayload(publication.Payload, publication.PayloadEscaped == true);
                var (header, body, kind) = EncodeDirect(id, 1, Kinds.Event, payload, null, held: false,
                    new(candidate.Key!, candidate.Wait!), eventOccurrence: occurrence);
                if (!FitsEnvelope(header, body)) throw SourceChanged();
                await RootEventAdmission.EnqueueRetainedLiveAsync(db, new MessageEntity
                {
                    Id = delivery, InboxScope = InboxKey.FoundationOccurrenceScope, Target = candidate.Actor!, Partition = position.Partition!.Value,
                    Kind = kind, Start = header, Payload = body
                }, publication.KeepUntil!.Value, bind, token);
            }
        }
        if (await statements.AdvanceCursorAsync(db, candidate, position.After,
            publication.Ordinal ?? publication.PageEnd ?? position.Through, bind, token) != 1) throw SourceChanged();
        return true;
    }

    internal static async Task RememberPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (deliveryIds.Length == 0) return;
        if (await LiveWaitStatements.For(db).RememberPublishedAsync(db, occurrence, deliveryIds, bind, token) != deliveryIds.Length)
            throw SourceChanged();
    }

    internal static async Task<HashSet<string>> ClaimPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var claimed = await LiveWaitStatements.For(db).ClaimPublishedAsync(db, occurrence, deliveryIds, bind, token);
        return claimed.ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<bool> RememberAsync(KernelDb db, string occurrence, string delivery,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        await LiveWaitStatements.For(db).RememberAsync(db, occurrence, delivery, bind, token) == 1;

    private static StoreFormatException SourceChanged() => new("The pinned public event live wait source changed.");
}
