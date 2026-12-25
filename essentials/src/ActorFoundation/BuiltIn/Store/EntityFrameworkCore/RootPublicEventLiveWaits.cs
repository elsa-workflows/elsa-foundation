using Kernel.Durable;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal static class RootPublicEventLiveWaits
{
    internal sealed record Candidate(string Tenant, string Key, string Actor, string Wait, string Registration);

    // Ordinary waits use insert-if-absent. A second Subscribe cannot upgrade a wait that was already present.
    internal static async Task<SubscriptionRow[]> NewAsync(KernelDb db, SubscriptionRow[] proposed, CancellationToken token)
    {
        var packed = Json.Write(proposed.Select((wait, index) => new { wait.Key, Actor = wait.Instance, wait.Wait, index }));
        var absent = await LiveWaitStatements.For(db).FindAbsentAsync(db, packed, token);
        return absent.Select(index => proposed[index]).ToArray();
    }

    internal static async Task CaptureAsync(KernelDb db, IReadOnlyList<SubscriptionRow> waits, long now, CancellationToken token)
    {
        foreach (var group in waits.GroupBy(w => w.Tenant!).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var retainedFrom = await RootPublicEventPublications.RetentionThresholdAsync(db, group.Key, now, token);
            // Record the key's high-water ordinal by index. The owner applies eligibility in its later bounded catch-up steps.
            var packed = Json.Write(group.Select(w => new { w.Key, Actor = w.Instance, w.Wait, registration = Guid.NewGuid().ToString("N") }));
            if (await LiveWaitStatements.For(db).InsertCursorsAsync(db, group.Key, packed, retainedFrom, token) != group.Count())
                throw RowsChanged();
        }
    }

    internal static Task<Candidate?> FindAsync(KernelDb db, CancellationToken token) =>
        LiveWaitStatements.For(db).FindCatchUpAsync(db, token);

    internal static async Task<bool> CatchUpAsync(KernelDb db, Candidate candidate,
        CancellationToken token)
    {
        var statements = LiveWaitStatements.For(db);
        var position = await statements.ReadPositionAsync(db, candidate, token);
        if (position is null)
        {
            // An inactive wait has no coverage. Drop the cursor if a lifecycle operation left its base row behind.
            return await statements.DeleteCursorAsync(db, candidate, token) == 1;
        }

        var publication = await statements.ReadPublicationAsync(db, candidate, position, token);
        if (publication.Occurrence is { } occurrence)
        {
            var id = DurableKeyJson.Read<string>(publication.EventId!);
            var delivery = PublicEventOccurrence(position.Reference, occurrence, id, candidate.Wait);
            var skipped = await EfStore.ReadSkippedParkEventWaitsAsync(db, candidate.Key, id, [position.Reference], token);
            if (!skipped.Contains((position.Reference, candidate.Wait)) &&
                await RememberAsync(db, occurrence, delivery, token))
            {
                var payload = DecodePayload(publication.Payload, publication.PayloadEscaped == true);
                var (header, body, kind) = EncodeDirect(id, 1, Kinds.Event, payload, null, held: false,
                    new(candidate.Key, candidate.Wait), eventOccurrence: occurrence);
                if (!FitsEnvelope(header, body)) throw RowsChanged();
                await RootEventAdmission.EnqueueRetainedLiveAsync(db, new MessageEntity
                {
                    Id = delivery, InboxScope = InboxKey.FoundationOccurrenceScope, Target = candidate.Actor, Partition = position.Partition,
                    Kind = kind, Start = header, Payload = body
                }, publication.KeepUntil!.Value, token);
            }
        }
        if (await statements.AdvanceCursorAsync(db, candidate, position.After,
            publication.Ordinal ?? publication.PageEnd ?? position.Through, token) != 1) throw RowsChanged();
        return true;
    }

    internal static async Task RememberPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token)
    {
        if (deliveryIds.Length == 0) return;
        if (await LiveWaitStatements.For(db).RememberPublishedAsync(db, occurrence, deliveryIds, token) != deliveryIds.Length)
            throw RowsChanged();
    }

    internal static async Task<HashSet<string>> ClaimPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token)
    {
        var claimed = await LiveWaitStatements.For(db).ClaimPublishedAsync(db, occurrence, deliveryIds, token);
        return claimed.ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<bool> RememberAsync(KernelDb db, string occurrence, string delivery, CancellationToken token) =>
        await LiveWaitStatements.For(db).RememberAsync(db, occurrence, delivery, token) == 1;

    private static StoreFormatException RowsChanged() => new("The public event live wait rows changed under the key lock.");
}
