using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of managed schedules for one engine (#6350 step 3): the lineage that ties schedule roots to their
/// children, and the store's schedule owner mode. A member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class RootScheduleStatements
{
    internal sealed record LineageMember(string Tenant, string RootReference, bool Retired);
    internal sealed record OwnerMode(string? ScheduleActor);

    internal static RootScheduleStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootScheduleStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootScheduleStatements.Instance
        : throw new NotSupportedException("Managed schedules have no statements for this database engine.");

    /// <summary>The lineage row of the root reference, if any.</summary>
    internal abstract Task<LineageMember?> ReadLineageMemberAsync(KernelDb db, string reference, CancellationToken token);

    /// <summary>Adds the children to the lineage of <paramref name="rootReference"/>. Returns the number of rows inserted.</summary>
    internal abstract Task<int> InsertLineageChildrenAsync(KernelDb db, string tenant, string rootReference, string[] childReferences,
        CancellationToken token);

    /// <summary>
    /// Marks the lineage member retired once the actor's delete entry is journaled at <paramref name="position"/>. Returns the number
    /// of rows updated.
    /// </summary>
    internal abstract Task<int> RetireLineageMemberAsync(KernelDb db, string tenant, string reference, string actor, int partition,
        long position, CancellationToken token);

    /// <summary>Binds an unbound owner mode to <paramref name="expected"/>. A bound mode is left as it is.</summary>
    internal abstract Task BindOwnerModeAsync(KernelDb db, string expected, CancellationToken token);

    /// <summary>The tenant's schedule root for the key with its birth, if any.</summary>
    internal abstract Task<StoredScheduleRoot?> FindRootAsync(KernelDb db, string tenant, string key, CancellationToken token);

    /// <summary>The last control applied to the tenant's key, if any.</summary>
    internal abstract Task<ScheduleControlMark?> ReadControlAsync(KernelDb db, string tenant, string key, CancellationToken token);

    /// <summary>Writes the first control of the key. Returns 0 when one exists.</summary>
    internal abstract Task<int> InsertControlAsync(KernelDb db, ScheduleControlMark next, CancellationToken token);

    /// <summary>Replaces <paramref name="prior"/> with the later <paramref name="next"/>. Returns 0 when the stored control is no longer <paramref name="prior"/>.</summary>
    internal abstract Task<int> AdvanceControlAsync(KernelDb db, ScheduleControlMark next, ScheduleControlMark prior, CancellationToken token);

    /// <summary>
    /// The birth an accepted occurrence names, if any, with whether its lineage receipt exists and, with
    /// <paramref name="confirmRetirement"/>, whether the birth and its descendants are retired.
    /// </summary>
    internal abstract Task<StoredWorkflowBirth?> ReadOccurrenceBirthAsync(KernelDb db, string reference, bool confirmRetirement, CancellationToken token);

    /// <summary>The store's owner mode row, if any.</summary>
    internal abstract Task<OwnerMode?> ReadOwnerModeAsync(KernelDb db, CancellationToken token);
}
