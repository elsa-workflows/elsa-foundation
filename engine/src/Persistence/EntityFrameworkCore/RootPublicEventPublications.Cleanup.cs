using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal static partial class RootPublicEventPublications
{
    /// <summary>The most events that one pass cleans up.</summary>
    internal const int CleanupPage = 100;

    private const int ReceiptPage = 1_000;

    internal sealed record CleanupKey(string Key, long Ordinal);

    internal static async Task<List<CleanupKey>> FindCleanupAsync(EngineDb db, long now, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await Expired(engine, now).OrderBy(row => row.CleanupAt).ThenBy(row => row.Ordinal).Take(CleanupPage)
            .Select(row => new CleanupKey(row.Key, row.Ordinal)).ToListAsync(token);
    }

    /// <summary>
    /// Deletes those of <paramref name="candidates"/> that are still expired, and only the payload of an event whose receipt is not. The caller
    /// holds the locks of their keys, so no workflow starts to wait for them meanwhile.
    /// </summary>
    internal static async Task<bool> CleanupAsync(EngineDb db, IReadOnlyCollection<CleanupKey> candidates, long now, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var ordinals = candidates.Select(candidate => candidate.Ordinal).ToArray();
        var expired = await Expired(engine, now).Where(row => ordinals.Contains(row.Ordinal))
            .Select(row => new { row.Ordinal, row.Tenant, row.Occurrence, row.ReceiptUntil, Kept = row.CleanupAt == row.KeepUntil ? row.KeepUntil : null })
            .ToListAsync(token);
        if (expired.Count == 0) return false;
        foreach (var tenant in expired.Where(row => row.Kept is not null).GroupBy(row => row.Tenant).OrderBy(tenant => tenant.Key, StringComparer.Ordinal))
            await RaiseHorizonAsync(db, engine, tenant.Key, tenant.Max(row => row.Kept!.Value), token);

        // Events with many deliveries take several passes. They stay until the receipt of the last delivery is gone.
        var occurrences = expired.Select(row => row.Occurrence).ToArray();
        var receipts = engine.Set<EventLiveReceiptEntity>().Where(row => occurrences.Contains(row.Occurrence));
        var page = await receipts.OrderBy(row => row.Occurrence).ThenBy(row => row.Delivery).Take(ReceiptPage)
            .Select(row => new { row.Occurrence, row.Delivery }).ToListAsync(token);
        if (page.Count == ReceiptPage)
        {
            // Two deletes, because the database can find the rows of each directly by key.
            var last = page[^1];
            var complete = page.Select(row => row.Occurrence).Where(occurrence => occurrence != last.Occurrence).Distinct().ToArray();
            if (complete.Length > 0) await receipts.Where(row => complete.Contains(row.Occurrence)).ExecuteDeleteAsync(token);
            await receipts.Where(row => row.Occurrence == last.Occurrence && string.Compare(row.Delivery, last.Delivery) <= 0).ExecuteDeleteAsync(token);
            return true;
        }
        await receipts.ExecuteDeleteAsync(token);

        var closed = expired.Where(row => row.ReceiptUntil >= now).Select(row => row.Ordinal).ToArray();
        if (closed.Length > 0)
            await engine.Set<EventPublicationEntity>().Where(row => closed.Contains(row.Ordinal)).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.Payload, (string?)null).SetProperty(row => row.PayloadEscaped, false)
                .SetProperty(row => row.KeepUntil, (long?)null).SetProperty(row => row.CleanupAt, row => row.ReceiptUntil!.Value), token);
        var deleted = expired.Where(row => !closed.Contains(row.Ordinal)).ToArray();
        if (deleted.Length > 0)
        {
            var (deletedOrdinals, deletedOccurrences) = (Array.ConvertAll(deleted, row => row.Ordinal), Array.ConvertAll(deleted, row => row.Occurrence));
            await engine.Set<EventDispatchEntity>().Where(row => deletedOccurrences.Contains(row.Occurrence)).ExecuteDeleteAsync(token);
            await engine.Set<EventPublicationEntity>().Where(row => deletedOrdinals.Contains(row.Ordinal)).ExecuteDeleteAsync(token);
        }
        return true;
    }

    /// <summary>
    /// The events whose time is over, except one that is still being delivered, one that a waiting workflow has yet to look at, and one that could
    /// not be delivered while its receipt says so.
    /// </summary>
    private static IQueryable<EventPublicationEntity> Expired(EngineDbContext engine, long now)
    {
        const int pending = (int)Contract.PublicationStatus.Pending, deadLettered = (int)Contract.PublicationStatus.DeadLettered;
        var (waits, dispatches) = (engine.Set<StoredWait>(), engine.Set<EventDispatchEntity>());
        return engine.Set<EventPublicationEntity>().Where(row => row.CleanupAt < now &&
            !waits.Any(wait => wait.Tenant == row.Tenant && wait.Key == row.Key && row.KeepUntil >= wait.RetainFrom && row.CleanupAt == row.KeepUntil &&
                row.Ordinal > wait.CatchAfter && row.Ordinal <= wait.CatchThrough) &&
            // Not Any: MySQL would then compare all expired events before it takes the first page.
            dispatches.Where(dispatch => dispatch.Occurrence == row.Occurrence &&
                (dispatch.Status == pending || dispatch.Status == deadLettered && row.ReceiptUntil >= now)).Max(dispatch => (int?)dispatch.Status) == null);
    }
}
