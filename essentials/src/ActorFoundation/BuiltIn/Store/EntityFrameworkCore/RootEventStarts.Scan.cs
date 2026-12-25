using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

internal static partial class RootEventStarts
{
    internal static Task<long> ReadPendingTailAsync(KernelDb db, string tenant, CancellationToken token)
    {
        RequireTransaction(db);
        return StartTargetStatements.For(db).ReadPendingTailAsync(db, tenant, token);
    }

    internal static async Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(KernelDb db, string tenant,
        long after, long through, int limit, CancellationToken token)
    {
        RequireTransaction(db);
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(through, after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, PageSize);
        var rows = await StartTargetStatements.For(db).ReadPendingPageAsync(db, tenant, after, through, limit, token);
        return rows.Select(row => new EventStartScanItem(row.Ordinal,
            Project(tenant, new(row.Id, row.Slot, row.Revision, row.EventId, row.Key, row.Payload, row.Authority, null, false)))).ToArray();
    }
}
