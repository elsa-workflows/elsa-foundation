using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of public Event publications for one engine (#6350 step 3): the retained publication and its
/// receipt, the tenant's retention horizon, and the cleanup of expired publications. A member owns one operation's
/// statements, parameters and result reading.
/// </summary>
internal abstract class PublicationStatements
{
    internal sealed record CleanupPublication(string Occurrence, long? ReceiptUntil, long? ClosedKeepUntil);

    internal static PublicationStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresPublicationStatements.Instance
        : db.Database.IsSqlite() ? SqlitePublicationStatements.Instance
        : throw new NotSupportedException("Public Event publications have no statements for this database engine.");

    /// <summary>
    /// The latest publication of the operation whose receipt is kept at <paramref name="now"/> or whose dispatch is pending,
    /// with its status.
    /// </summary>
    internal abstract Task<RootPublicEventPublications.StoredPublication?> ReadReplayAsync(KernelDb db, string tenant, string key,
        string operation, long now, CancellationToken token);

    /// <summary>The installed virtual partition count of the root issuer.</summary>
    internal abstract Task<List<int>> ReadPartitionsAsync(KernelDb db,
        CancellationToken token);

    /// <summary>Drops the receipt of the operation's earlier publications.</summary>
    internal abstract Task<int> ClearReceiptsAsync(KernelDb db, string tenant, string key, string operation, CancellationToken token);

    /// <summary>Records the publication.</summary>
    internal abstract Task<int> InsertAsync(KernelDb db, string tenant, string key, string id, string operation, Guid incarnation,
        string occurrence, string? payload, bool escaped, long now, long? receiveThrough, long? keepThrough, CancellationToken token);

    /// <summary>Gives the tenant a retention horizon at zero when it has none.</summary>
    internal abstract Task<int> EnsureHorizonAsync(KernelDb db, string tenant,
        CancellationToken token);

    /// <summary>The tenant's retention horizon, which no other writer can change until the transaction ends.</summary>
    internal abstract Task<List<long>> ReadHorizonAsync(KernelDb db, string tenant,
        CancellationToken token);

    /// <summary>Raises the tenant's retention horizon to <paramref name="sweptThrough"/>. Returns how many it wrote.</summary>
    internal abstract Task<int> AdvanceHorizonAsync(KernelDb db, string tenant, long sweptThrough, CancellationToken token);

    /// <summary>The first publication expired before <paramref name="now"/> that nothing still covers.</summary>
    internal abstract Task<RootPublicEventPublications.CleanupKey?> FindCleanupAsync(KernelDb db, long now, CancellationToken token);

    /// <summary>The target publication when it expired before <paramref name="now"/> and nothing still covers it.</summary>
    internal abstract Task<CleanupPublication?> ReadCleanupAsync(KernelDb db, RootPublicEventPublications.CleanupKey target, long now, CancellationToken token);

    /// <summary>Deletes one page of the publication's live delivery receipts. Returns how many it deleted.</summary>
    internal abstract Task<int> PruneLiveReceiptsAsync(KernelDb db, string occurrence,
        CancellationToken token);

    /// <summary>
    /// Deletes one page of the publication's captured start intents that have their root, within the park recovery credit.
    /// Returns how many it deleted.
    /// </summary>
    internal abstract Task<int> PruneBoundTargetsAsync(KernelDb db, string tenant, string occurrence, CancellationToken token);

    /// <summary>Drops the publication's payload and keeps its receipt until it lapses. Returns how many it changed.</summary>
    internal abstract Task<int> CloseAsync(KernelDb db, RootPublicEventPublications.CleanupKey target, CancellationToken token);

    /// <summary>Deletes the publication. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteAsync(KernelDb db, RootPublicEventPublications.CleanupKey target, string occurrence, CancellationToken token);
}
