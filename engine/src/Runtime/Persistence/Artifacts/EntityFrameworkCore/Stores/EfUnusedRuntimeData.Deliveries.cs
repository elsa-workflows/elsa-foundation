using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal sealed partial class EfUnusedRuntimeData
{
    // Until then a repeated request or event is recognised and does not start its workflows again.
    private static readonly TimeSpan DeliveryRetention = TimeSpan.FromDays(7);
    // Until then an operator can look into it and retry.
    private static readonly TimeSpan FailedDeliveryRetention = TimeSpan.FromDays(30);

    public async Task<bool> DeleteDeliveriesAsync(int limit, CancellationToken cancellationToken)
    {
        var scopeHash = Hash(RequireScope(access));
        var now = clock.GetUtcNow();
        var before = (now - DeliveryRetention).UtcTicks;
        var more = false;
        foreach (var (status, retention) in new[]
        {
            (RuntimePostCommitOutboxStatus.Delivered, DeliveryRetention), (RuntimePostCommitOutboxStatus.Cancelled, DeliveryRetention),
            (RuntimePostCommitOutboxStatus.FailedFinal, FailedDeliveryRetention)
        })
        {
            var recordedBefore = (now - retention).UtcTicks;
            var old = Settled(status).Where(row => row.ScopeKeyHash == scopeHash && row.RecordedAtUtcTicks < recordedBefore);
            var ids = await old.OrderBy(row => row.RecordedAtUtcTicks).Take(limit).Select(row => row.Id).ToArrayAsync(cancellationToken);
            // Checks again: an operator can have retried one meanwhile.
            if (ids.Length > 0) await old.Where(row => ids.Contains(row.Id)).ExecuteDeleteAsync(cancellationToken);
            more |= ids.Length == limit;
        }
        // Receipts have no scope: one tenant's pass deletes the old ones of all.
        var receipts = await context.AuthoredEventCohorts.Where(row => row.AcceptedAtUtcTicks < before)
            .OrderBy(row => row.AcceptedAtUtcTicks).Take(limit).Select(row => row.Id).ToArrayAsync(cancellationToken);
        if (receipts.Length > 0)
            await context.AuthoredEventCohorts.Where(row => receipts.Contains(row.Id)).ExecuteDeleteAsync(cancellationToken);
        return more || receipts.Length == limit;
    }

    private IQueryable<RuntimePostCommitOutboxEntity> Settled(RuntimePostCommitOutboxStatus status)
    {
        var value = (int)status;
        return context.RuntimePostCommitOutbox.Where(row => row.Status == value);
    }
}
