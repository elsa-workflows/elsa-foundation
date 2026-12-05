using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of authored standalone Events for one engine (#6350 step 3): the publisher scope the store
/// relays, and the transfers an authored publication leaves for the relay. A member owns one operation's statements,
/// parameters and result reading. <c>bind</c> is the caller's source check, which <see cref="RootPublicEventStarts.Bind"/>
/// applies to the member's statement text; SQLite passes none.
/// </summary>
internal abstract class StandaloneEventStatements
{
    internal sealed record HostSelection(bool SourceReady, bool? Installed, string? Tenant);
    internal sealed record Transfer(string Occurrence, string Publisher, int Partition, string EventName,
        string? Payload, bool PayloadEscaped, long CommittedAt, string Fingerprint);

    internal static StandaloneEventStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresStandaloneEventStatements.Instance
        : db.Database.IsSqlite() ? SqliteStandaloneEventStatements.Instance
        : throw new NotSupportedException("Authored standalone Events have no statements for this database engine.");

    /// <summary>Installs the publisher scope of a new store; null disables the relay.</summary>
    internal abstract Task<int> InsertHostAsync(KernelDb db, string? tenant, CancellationToken token);

    /// <summary>
    /// The installed publisher scope, with whether the source is ready. With <paramref name="allowsDisabled"/>, a store that may
    /// disable the relay holds the scope against change until the transaction ends.
    /// </summary>
    internal abstract Task<HostSelection> ReadHostAsync(KernelDb db, bool allowsDisabled, Func<FormattableString, FormattableString>? bind,
        CancellationToken token);

    /// <summary>
    /// Records the transfer of an authored publication, bound to the publisher's exact committed birth. Returns 0 when the
    /// birth or the scope does not match or the source is not ready.
    /// </summary>
    internal abstract Task<int> InsertTransferAsync(KernelDb db, EfStore.WorkerRoot root, string occurrence, string tenant, string name,
        string? payload, bool escaped, long committed, string fingerprint, Func<FormattableString, FormattableString>? bind,
        CancellationToken token);

    /// <summary>
    /// The next transfers after <paramref name="committedAfter"/> and <paramref name="occurrenceAfter"/> in commit order, up to
    /// <paramref name="pageSize"/> and the message content budget. The first transfer is always in the page.
    /// </summary>
    internal abstract Task<List<Transfer>> ReadTransfersAsync(KernelDb db, long committedAfter, string occurrenceAfter, int pageSize,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Deletes the acknowledged transfer while the scope still relays to <paramref name="tenant"/>. Returns how many it deleted.</summary>
    internal abstract Task<int> DeleteTransferAsync(KernelDb db, string occurrence, string fingerprint, string tenant,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);
}
