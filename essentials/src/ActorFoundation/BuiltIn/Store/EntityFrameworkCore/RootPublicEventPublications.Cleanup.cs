namespace Kernel.EntityFramework;

internal static partial class RootPublicEventPublications
{
    internal sealed record CleanupKey(bool SourceReady, string? Tenant, string? Key, long? Ordinal);

    internal static async Task<CleanupKey?> FindCleanupAsync(KernelDb db, long now, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        var next = await PublicationStatements.For(db).FindCleanupAsync(db, now, db.UsesRootPagedPublicEvents, bind, token);
        RequireCleanupSource(next.SourceReady);
        return next.Ordinal is null ? null : next;
    }

    // The key lock or the SQLite writer serializes this expiry with registration. A registration
    // entitled to an event before its expiry keeps that payload until delivery or removal.
    internal static async Task<bool> CleanupAsync(KernelDb db, CleanupKey target, long now,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var statements = PublicationStatements.For(db);
        var expired = await statements.ReadCleanupAsync(db, target, now, db.UsesRootPagedPublicEvents, bind, token);
        RequireCleanupSource(expired.SourceReady);
        if (expired.Occurrence is null) return false;
        if (expired.ClosedKeepUntil is { } closedKeepUntil)
        {
            await AdvanceRetentionAsync(db, target.Tenant!, closedKeepUntil, bind, token);
            if (db.UsesRootPagedPublicEvents)
            {
                if (await statements.PruneLiveReceiptsAsync(db, expired.Occurrence, bind, token) > 0)
                    return true;
            }
            else
            {
                await statements.DeleteLiveReceiptsAsync(db, expired.Occurrence, bind, token);
            }
        }

        if (db.UsesRootPagedPublicEvents)
        {
            if (await statements.PruneBoundTargetsAsync(db, target.Tenant!, expired.Occurrence, bind, token) > 0)
                return true;
        }
        else
        {
            await statements.DeleteBoundTargetsAsync(db, target.Tenant!, expired.Occurrence, bind, token);
        }

        var rows = expired.ReceiptUntil >= now
            ? await statements.CloseAsync(db, target, bind, token)
            : await statements.DeleteAsync(db, target, bind, token);
        RequireCleanupSource(rows == 1);
        return true;
    }

    private static void RequireCleanupSource(bool ready)
    {
        if (!ready) throw new StoreFormatException("The pinned public event source changed during cleanup.");
    }
}
