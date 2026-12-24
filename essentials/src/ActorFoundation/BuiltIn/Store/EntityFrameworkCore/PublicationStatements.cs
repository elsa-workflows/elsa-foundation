using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of public Event publications for one engine (#6350 step 3): the retained publication and its
/// receipt, the tenant's retention horizon, and the cleanup of expired publications. A member owns one operation's
/// statements, parameters and result reading. <c>bind</c> is the caller's source check, which
/// <see cref="RootPublicEventStarts.Bind"/> applies to the member's statement text; SQLite passes none. <c>paged</c> says
/// whether the store keeps paged public Event dispatch rows.
/// </summary>
internal abstract class PublicationStatements
{
    internal sealed record CleanupPublication(bool SourceReady, string? Occurrence, long? ReceiptUntil, long? ClosedKeepUntil);

    internal static PublicationStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresPublicationStatements.Instance
        : db.Database.IsSqlite() ? SqlitePublicationStatements.Instance
        : throw new NotSupportedException("Public Event publications have no statements for this database engine.");

    /// <summary>
    /// The latest publication of the operation whose receipt is kept at <paramref name="now"/> or whose dispatch is pending,
    /// with its status. One row carries whether the source is ready; with no such publication it names no incarnation.
    /// </summary>
    internal abstract Task<List<RootPublicEventPublications.StoredPublication>> ReadReplayAsync(KernelDb db, string tenant, string key,
        string operation, long now, bool paged, Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>The installed virtual partition count of the root issuer, one row when the source is ready and none otherwise.</summary>
    internal abstract Task<List<int>> ReadPartitionsAsync(KernelDb db, Func<FormattableString, FormattableString> bindSource,
        CancellationToken token);

    /// <summary>Drops the receipt of the operation's earlier publications.</summary>
    internal abstract Task<int> ClearReceiptsAsync(KernelDb db, string tenant, string key, string operation,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>Records the publication. Returns 0 when the source is not ready.</summary>
    internal abstract Task<int> InsertAsync(KernelDb db, string tenant, string key, string id, string operation, Guid incarnation,
        string occurrence, string? payload, bool escaped, long now, long? receiveThrough, long? keepThrough,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token);

    /// <summary>Gives the tenant a retention horizon at zero when it has none.</summary>
    internal abstract Task<int> EnsureHorizonAsync(KernelDb db, string tenant, Func<FormattableString, FormattableString>? bind,
        CancellationToken token);

    /// <summary>The tenant's retention horizon, which no other writer can change until the transaction ends.</summary>
    internal abstract Task<List<long>> ReadHorizonAsync(KernelDb db, string tenant, Func<FormattableString, FormattableString>? bind,
        CancellationToken token);

    /// <summary>Raises the tenant's retention horizon to <paramref name="sweptThrough"/>. Returns how many it wrote.</summary>
    internal abstract Task<int> AdvanceHorizonAsync(KernelDb db, string tenant, long sweptThrough,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>The first publication expired before <paramref name="now"/> that nothing still covers, with whether the source is ready.</summary>
    internal abstract Task<RootPublicEventPublications.CleanupKey> FindCleanupAsync(KernelDb db, long now, bool paged,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>The target publication when it expired before <paramref name="now"/> and nothing still covers it.</summary>
    internal abstract Task<CleanupPublication> ReadCleanupAsync(KernelDb db, RootPublicEventPublications.CleanupKey target, long now,
        bool paged, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Deletes every live delivery receipt of the publication.</summary>
    internal abstract Task<int> DeleteLiveReceiptsAsync(KernelDb db, string occurrence, Func<FormattableString, FormattableString>? bind,
        CancellationToken token);

    /// <summary>Deletes one page of the publication's live delivery receipts. Returns how many it deleted.</summary>
    internal abstract Task<int> PruneLiveReceiptsAsync(KernelDb db, string occurrence, Func<FormattableString, FormattableString>? bind,
        CancellationToken token);

    /// <summary>Deletes every captured start intent of the publication that has its root.</summary>
    internal abstract Task<int> DeleteBoundTargetsAsync(KernelDb db, string tenant, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// Deletes one page of the publication's captured start intents that have their root, within the park recovery credit.
    /// Returns how many it deleted.
    /// </summary>
    internal abstract Task<int> PruneBoundTargetsAsync(KernelDb db, string tenant, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Drops the publication's payload and keeps its receipt until it lapses. Returns how many it changed.</summary>
    internal abstract Task<int> CloseAsync(KernelDb db, RootPublicEventPublications.CleanupKey target,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Deletes the publication. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteAsync(KernelDb db, RootPublicEventPublications.CleanupKey target,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);
}
