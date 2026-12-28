using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Gives a workflow that begins to wait the events that are still kept for its key. The wait remembers which of them it has yet to look at, and
/// a host goes through them afterwards. Whoever changes a wait holds the lock of its key.
/// </summary>
internal static class RootPublicEventLiveWaits
{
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

    private static StoreFormatException RowsChanged() => new("The public event live wait rows changed under the key lock.");
}
