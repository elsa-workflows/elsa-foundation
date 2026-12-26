using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Gives a workflow that begins to wait the events that are still kept for its key. The wait remembers which of them it has yet to look at, and
/// a host goes through them afterwards. Whoever changes a wait holds the lock of its key.
/// </summary>
internal static class RootPublicEventLiveWaits
{
    internal sealed record Candidate(string Key, string Actor, string Wait, string Registration);

    /// <summary>The waits that are not stored yet. A wait that is there already does not get the kept events a second time.</summary>
    internal static async Task<SubscriptionRow[]> NewAsync(EngineDb db, SubscriptionRow[] proposed, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var (keys, actors) = (Array.ConvertAll(proposed, wait => wait.Key), Array.ConvertAll(proposed, wait => wait.Instance));
        var stored = await engine.Set<StoredWait>().Where(wait => keys.Contains(wait.Key) && actors.Contains(wait.Actor))
            .Select(wait => new { wait.Key, wait.Actor, wait.Wait }).ToHashSetAsync(token);
        return Array.FindAll(proposed, wait => !stored.Contains(new { wait.Key, Actor = wait.Instance, wait.Wait }));
    }

    /// <summary>Lets <paramref name="added"/>, which this transaction stored, look at the events that are kept now.</summary>
    internal static async Task CaptureAsync(EngineDb db, IReadOnlyList<SubscriptionRow> added, long now, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var publications = engine.Set<EventPublicationEntity>();
        foreach (var tenant in added.GroupBy(wait => wait.Tenant!).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var retainFrom = await RootPublicEventPublications.RetentionThresholdAsync(db, engine, tenant.Key, now, token);
            var (keys, actors) = (tenant.Select(wait => wait.Key).ToArray(), tenant.Select(wait => wait.Instance).ToArray());
            var stored = await engine.Set<StoredWait>().Where(wait => keys.Contains(wait.Key) && actors.Contains(wait.Actor))
                .Select(wait => new { Wait = wait, Last = publications.Where(row => row.Tenant == tenant.Key && row.Key == wait.Key).Max(row => (long?)row.Ordinal) })
                .ToDictionaryAsync(row => (row.Wait.Key, row.Wait.Actor, row.Wait.Wait), token);
            foreach (var wait in tenant)
            {
                var (row, last) = stored.TryGetValue((wait.Key, wait.Instance, wait.Wait), out var found) ? (found.Wait, found.Last) : throw RowsChanged();
                (row.Tenant, row.Registration, row.RetainFrom, row.CatchAfter, row.CatchThrough) = (tenant.Key, Guid.NewGuid().ToString("N"), retainFrom, 0, last);
            }
        }
        await engine.SaveChangesAsync(token);
    }

    /// <summary>One wait that has kept events to look at.</summary>
    internal static async Task<Candidate?> FindAsync(EngineDb db, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await engine.Set<StoredWait>().Where(wait => wait.CatchThrough != null)
            .OrderBy(wait => wait.Key).ThenBy(wait => wait.Actor).ThenBy(wait => wait.Wait)
            .Select(wait => new Candidate(wait.Key, wait.Actor, wait.Wait, wait.Registration!)).FirstOrDefaultAsync(token);
    }

    /// <summary>Looks at the next kept events for one wait, and delivers the first that it is entitled to. False when the wait is gone.</summary>
    internal static async Task<bool> CatchUpAsync(EngineDb db, Candidate candidate, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        // The workflow is held first, so that it cannot end or stop waiting meanwhile.
        var workflow = await EngineDialect.For(db).HoldShared<StoredActor>(engine, "\"Id\" = {0}", candidate.Actor).Select(row => new
        {
            row.Partition, row.Reference, row.Revision, Runs = row.Status == (int)InstanceStatus.Running && !row.Retired && row.ParkAt == null
        }).SingleOrDefaultAsync(token);
        var wait = await engine.Set<StoredWait>().SingleOrDefaultAsync(row => row.Key == candidate.Key && row.Actor == candidate.Actor &&
            row.Wait == candidate.Wait && row.Registration == candidate.Registration, token);
        if (wait is not { Tenant: { } tenant, CatchAfter: { } after, CatchThrough: { } through, RetainFrom: { } retainFrom }) return false;
        if (workflow is not { Runs: true, Reference: { } reference })
        {
            (wait.Tenant, wait.Registration, wait.RetainFrom, wait.CatchAfter, wait.CatchThrough) = (null, null, null, null, null);
            await engine.SaveChangesAsync(token);
            return true;
        }

        var publications = engine.Set<EventPublicationEntity>();
        var page = await publications.Where(row => row.Tenant == tenant && row.Key == wait.Key && row.Ordinal > after && row.Ordinal <= through)
            .OrderBy(row => row.Ordinal).Take(InMemoryStore.ParkPageLimit).Select(row => new { row.Ordinal, row.KeepUntil, row.CleanupAt }).ToListAsync(token);
        var next = page.Find(row => row.KeepUntil >= retainFrom && row.CleanupAt == row.KeepUntil);
        var seen = next?.Ordinal ?? page.LastOrDefault()?.Ordinal ?? through;
        (wait.CatchAfter, wait.CatchThrough) = (seen, through > seen ? through : null);
        if (next is null)
        {
            await engine.SaveChangesAsync(token);
            return true;
        }

        var publication = await publications.AsNoTracking().SingleAsync(row => row.Ordinal == next.Ordinal, token);
        var eventId = DurableKeyJson.Read<string>(publication.EventId);
        var digest = FoundationRootCreator.OperationDigest(eventId);
        var skipped = await engine.Set<ParkSkippedEventEntity>()
            .AnyAsync(row => row.Reference == reference && row.Key == wait.Key && row.Wait == wait.Wait && row.Event == digest, token);
        var message = RootEventAdmission.Deliver(new(wait.Actor, wait.Wait, workflow.Partition, reference, workflow.Revision), wait.Key, eventId,
            publication.Occurrence, (publication.Payload, publication.PayloadEscaped), publication.KeepUntil!.Value);
        await RootEventAdmission.SendAsync(db, engine, skipped ? [] : await RootEventAdmission.ClaimAsync(engine, publication.Occurrence, [message], token), token);
        return true;
    }

    private static StoreFormatException RowsChanged() => new("The public event live wait rows changed under the key lock.");
}
