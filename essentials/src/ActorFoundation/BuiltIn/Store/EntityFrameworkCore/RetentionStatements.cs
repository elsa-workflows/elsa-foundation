using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of tenant retention for one engine (#6350 step 3): reading and applying a tenant's policy, the
/// newly eligible quote, and the transaction of one sweep page. Each member owns its engine's
/// transaction and format check.
/// </summary>
internal abstract class RetentionStatements
{
    internal static RetentionStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRetentionStatements.Instance
        : db.Database.IsSqlite() ? SqliteRetentionStatements.Instance
        : throw new NotSupportedException("Retention has no statements for this database engine.");

    /// <summary>The tenant's authenticated policy for the encoded actor <paramref name="type"/>, read from one snapshot.</summary>
    internal abstract Task<ActorRetentionPolicy> ReadPolicyAsync(KernelDb db, string tenant, string type, CancellationToken token);

    /// <summary>
    /// Applies <paramref name="proposed"/> to the tenant's policy at <paramref name="expectedRevision"/> in one transaction, quoting
    /// the newly eligible roots against the limit or a sealed confirmation.
    /// </summary>
    internal abstract Task<ActorRetentionPolicyChange> ApplyPolicyAsync(KernelDb db, string tenant, string type, long expectedRevision,
        ActorRetentionWindows proposed, RetentionMillis after, long automaticLimit, string? confirmation, CancellationToken token);

    /// <summary>Begins the transaction of one sweep page, which holds the store's format and policies against change.</summary>
    internal abstract Task<IDbContextTransaction> BeginSweepAsync(KernelDb db, CancellationToken token);

    /// <summary>The tenant's windows for the encoded actor <paramref name="type"/> and the database clock, inside a sweep.</summary>
    internal abstract Task<(RetentionMillis Windows, long AsOf)> ReadSweepPolicyAsync(KernelDb db, string tenant, string type, CancellationToken token);

    /// <summary>The clause that locks a run unless another connection holds it, or null where a sweep is the only writer.</summary>
    internal abstract string? LockFreeRoots { get; }

    /// <summary>
    /// The number of ended roots of the tenant and encoded actor <paramref name="type"/> that <paramref name="after"/> makes
    /// eligible beyond <paramref name="before"/>, at <paramref name="asOf"/> or the database clock.
    /// </summary>
    internal abstract Task<ActorRetentionQuote> ReadQuoteAsync(KernelDb db, string tenant, string type, string? label,
        RetentionMillis before, RetentionMillis after, long? asOf, CancellationToken token);
}
