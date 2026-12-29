using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Gives a workflow that begins to wait the events that are still kept for its key. The wait remembers which of them it has yet to look at, and
/// a host goes through them afterwards. Whoever changes a wait holds the lock of its key.
/// </summary>
internal static class RootPublicEventLiveWaits
{
    internal static Task<SubscriptionRow[]> NewAsync(EngineDb db, SubscriptionRow[] proposed, CancellationToken token) =>
        SubscriptionCatchUp.NewAsync(db, proposed, token);

    /// <summary>Lets <paramref name="added"/>, which this transaction stored, look at the events that are kept now.</summary>
    internal static async Task CaptureAsync(EngineDb db, IReadOnlyList<SubscriptionRow> added, long now, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var publications = engine.Set<EventPublicationEntity>();
        foreach (var tenant in added.GroupBy(wait => wait.Tenant!).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var retainFrom = await RootPublicEventPublications.RetentionThresholdAsync(db, engine, tenant.Key, now, token);
            var positions = publications.Where(row => row.Tenant == tenant.Key)
                .Select(row => new SubscriptionCatchUp.Publication { Key = row.Key, Ordinal = row.Ordinal });
            await SubscriptionCatchUp.CaptureAsync(engine, tenant.Key, tenant, positions, retainFrom, token);
        }
        await engine.SaveChangesAsync(token);
    }
}
