using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

internal static partial class RootEventStarts
{
    internal static async Task<long> ReadPendingTailAsync(KernelDb db, string tenant,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireScan(db, bind);
        var tail = await StartTargetStatements.For(db).ReadPendingTailAsync(db, tenant, bind, token);
        if (!tail.SourceReady) throw SourceChanged();
        return tail.Ordinal ?? 0;
    }

    internal static async Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(KernelDb db, string tenant,
        long after, long through, int limit, Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireScan(db, bind);
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(through, after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, PageSize);
        var rows = await StartTargetStatements.For(db).ReadPendingPageAsync(db, tenant, after, through, limit, bind, token);
        if (!rows[0].SourceReady) throw SourceChanged();
        return rows[0].Ordinal is null ? [] : rows.Select(row => new EventStartScanItem(row.Ordinal!.Value,
            Project(db, tenant, new(row.SourceReady, row.Id, row.Slot, row.Revision, row.EventId, row.Key, row.Payload, row.Authority, null, false)))).ToArray();
    }

    private static void RequireScan(KernelDb db, Func<FormattableString, FormattableString>? bind)
    {
        RequireTransaction(db, bind);
        if (!db.UsesRootEventStartScan) throw new StoreFormatException("An ordered Event target scan requires its qualified store profile.");
    }
}
