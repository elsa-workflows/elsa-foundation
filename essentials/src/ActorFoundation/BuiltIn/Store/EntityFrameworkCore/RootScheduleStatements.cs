using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of managed schedules for one engine (#6350 step 3): the lineage that ties schedule roots to their
/// children, and the store's schedule owner mode. A member owns one operation's statements, parameters and result reading.
/// </summary>
internal abstract class RootScheduleStatements
{
    internal sealed record LineageMember(bool SourceReady, string? Tenant, string? RootReference, bool? Retired);
    internal sealed record OwnerMode(bool SourceReady, int? Singleton, string? ScheduleActor);

    internal static RootScheduleStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootScheduleStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootScheduleStatements.Instance
        : throw new NotSupportedException("Managed schedules have no statements for this database engine.");

    /// <summary>
    /// The lineage table as a statement names it to reach the lineage's own rows. PostgreSQL excludes inheritance children, which
    /// can attach after the catalog check without a conflicting lock on the parent.
    /// </summary>
    internal abstract string LineageTable { get; }

    /// <summary>The lineage row of the root reference, if any, with whether the owned commit source is ready.</summary>
    internal abstract Task<LineageMember> ReadLineageMemberAsync(KernelDb db, string reference, CancellationToken token);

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
    internal abstract Task BindOwnerModeAsync(KernelDb db, string expected, Func<FormattableString, FormattableString>? bindSource,
        CancellationToken token);

    /// <summary>The store's owner mode row, if any, with whether the schedule source is ready.</summary>
    internal abstract Task<OwnerMode> ReadOwnerModeAsync(KernelDb db, Func<FormattableString, FormattableString>? bindSource,
        CancellationToken token);
}
