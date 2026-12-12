using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The Park inbox page read of a parked root for one engine (#6350 step 3). The member reads the kept deliveries, the Park
/// checkpoint and the clock in one snapshot, owns its engine's format and source checks, and builds the result inside that
/// read.
/// </summary>
internal abstract class ParkInboxStatements
{
    internal static ParkInboxStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresParkInboxStatements.Instance
        : db.Database.IsSqlite() ? SqliteParkInboxStatements.Instance
        : throw new NotSupportedException("The Park inbox has no statements for this database engine.");

    /// <summary>
    /// Up to <paramref name="limit"/> kept deliveries of the tenant's parked root <paramref name="reference"/> at
    /// <paramref name="mark"/> after <paramref name="after"/>, passed to <paramref name="build"/> with the read time.
    /// </summary>
    internal abstract Task<T> ReadAsync<T>(KernelDb db, string tenant, string reference, FoundationParkMark mark,
        long afterRevision, ParkPageCursor after, int limit, Func<List<ParkInboxProjection>, long, T> build, CancellationToken token);

    /// <summary>Whether <paramref name="error"/> says a relation or column the Park inbox read names does not exist.</summary>
    internal abstract bool IsUnreadableSchema(Exception error);
}
