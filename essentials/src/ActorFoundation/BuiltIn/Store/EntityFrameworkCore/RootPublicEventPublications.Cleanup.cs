namespace Kernel.EntityFramework;

internal static partial class RootPublicEventPublications
{
    internal sealed record CleanupKey(string Tenant, string Key, long Ordinal);

    internal static Task<CleanupKey?> FindCleanupAsync(KernelDb db, long now, CancellationToken token) =>
        PublicationStatements.For(db).FindCleanupAsync(db, now, token);

    // The key lock or the SQLite writer serializes this expiry with registration. A registration
    // entitled to an event before its expiry keeps that payload until delivery or removal.
    internal static async Task<bool> CleanupAsync(KernelDb db, CleanupKey target, long now, CancellationToken token)
    {
        var statements = PublicationStatements.For(db);
        var expired = await statements.ReadCleanupAsync(db, target, now, token);
        if (expired is null) return false;
        if (expired.ClosedKeepUntil is { } closedKeepUntil)
        {
            await AdvanceRetentionAsync(db, target.Tenant, closedKeepUntil, token);
            if (await statements.PruneLiveReceiptsAsync(db, expired.Occurrence, token) > 0)
                return true;
        }

        if (await statements.PruneBoundTargetsAsync(db, target.Tenant, expired.Occurrence, token) > 0)
            return true;

        var rows = expired.ReceiptUntil >= now
            ? await statements.CloseAsync(db, target, token)
            : await statements.DeleteAsync(db, target, expired.Occurrence, token);
        RequireWritten(rows >= 1);
        return true;
    }

    private static void RequireWritten(bool written)
    {
        if (!written) throw new StoreFormatException("The public event rows changed under the key lock during cleanup.");
    }
}
