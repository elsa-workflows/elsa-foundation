using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of tenant retention for one engine (#6350 step 3): reading and applying a tenant's policy, the
/// policy that operator admission and retention deletes see, and the newly eligible quote. Each member owns its engine's
/// transaction, source pin and format checks, as the callers ran them before; the callers keep their profile checks.
/// </summary>
internal abstract class RetentionStatements
{
    /// <summary>Reads the tenant's effective policy for one actor type in a batch.</summary>
    internal delegate Task<(RetentionMillis Windows, long AsOf)> BatchPolicyReader(string tenant, string type);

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

    /// <summary>
    /// The tenant's policy inside an admission transaction, held against change until it ends. SQLite takes the admission
    /// clock <paramref name="now"/>; PostgreSQL reads its own clock against the pinned <paramref name="marker"/>.
    /// </summary>
    internal abstract Task<RetentionAdmissionPolicy> ReadAdmissionPolicyAsync(KernelDb db, string tenant, long? marker, long? now,
        CancellationToken token);

    /// <summary>
    /// Prepares the policy reads of one commit batch, in the commit's lock order, and returns the reader for each tenant and type.
    /// </summary>
    internal abstract Task<BatchPolicyReader> OpenBatchAsync(KernelDb db, uint? marker, CancellationToken token);

    /// <summary>
    /// The number of ended roots of the tenant and encoded actor <paramref name="type"/> that <paramref name="after"/> makes
    /// eligible beyond <paramref name="before"/>, at <paramref name="asOf"/> or the database clock.
    /// </summary>
    internal abstract Task<ActorRetentionQuote> ReadQuoteAsync(KernelDb db, string tenant, string type, string? label,
        RetentionMillis before, RetentionMillis after, long? asOf, CancellationToken token);
}
