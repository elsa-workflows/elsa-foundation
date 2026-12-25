using System.Text.Json;

namespace Kernel.EntityFramework;

internal static partial class RootPublicEventPublications
{
    /// <summary>The most publications one pass cleans up.</summary>
    internal const int CleanupPage = 100;

    internal sealed record CleanupKey(string Tenant, string Key, long Ordinal);

    internal static Task<List<CleanupKey>> FindCleanupAsync(KernelDb db, long now, CancellationToken token) =>
        PublicationStatements.For(db).FindCleanupAsync(db, now, token);

    // The key locks or the SQLite writer serialize this expiry with registration. A registration
    // entitled to an event before its expiry keeps that payload until delivery or removal.
    internal static async Task<bool> CleanupAsync(KernelDb db, IReadOnlyCollection<CleanupKey> targets, long now, CancellationToken token)
    {
        var statements = PublicationStatements.For(db);
        var expired = await statements.ReadCleanupAsync(db, targets, now, token);
        if (expired.Count == 0) return false;
        var closing = expired.Where(publication => publication.ClosedKeepUntil is not null).GroupBy(publication => publication.Tenant);
        foreach (var tenant in closing.OrderBy(tenant => tenant.Key, StringComparer.Ordinal))
            await AdvanceRetentionAsync(db, tenant.Key, tenant.Max(publication => publication.ClosedKeepUntil!.Value), token);

        // A publication with many deliveries takes several passes. It stays until its last delivery is gone.
        var page = JsonSerializer.Serialize(expired.Select(publication =>
            new object[] { publication.Tenant, publication.Key, publication.Ordinal, publication.Occurrence }));
        await statements.PruneLiveReceiptsAsync(db, page, token);
        await statements.PruneBoundTargetsAsync(db, page, token);
        await statements.CloseAsync(db, page, now, token);
        await statements.DeleteAsync(db, page, now, token);
        return true;
    }
}
