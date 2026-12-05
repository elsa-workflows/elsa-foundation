using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The schedule statements PostgreSQL and SQLite share. Each engine supplies how a statement names the lineage and owner mode
/// tables, how the owned commit source is proven, and the child insert.
/// </summary>
internal abstract class CommonRootScheduleStatements : RootScheduleStatements
{
    /// <summary>The prefix that makes a statement reach only the owner mode table's own rows.</summary>
    private protected abstract string Direct { get; }

    /// <summary>Resolves <c>/*lineage-source*/</c> to the proof that the owned commit source is ready.</summary>
    private protected abstract FormattableString BindLineageSource(KernelDb db, string format, FormattableString query);

    internal override Task<LineageMember> ReadLineageMemberAsync(KernelDb db, string reference, CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*lineage-source*/)
            SELECT source."Ready" AS "SourceReady", member."Tenant", member."RootReference", member."Retired"
            FROM source LEFT JOIN /*lineage-table*/ member ON source."Ready" AND member."Reference" = {reference}
            """;
        return db.Database.SqlQuery<LineageMember>(BindCommitSource(db, query)).SingleAsync(token);
    }

    internal override Task<int> RetireLineageMemberAsync(KernelDb db, string tenant, string reference, string actor, int partition,
        long position, CancellationToken token)
    {
        FormattableString update = $"""
            WITH source AS MATERIALIZED (/*lineage-source*/)
            UPDATE /*lineage-table*/ SET "Retired" = true
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND NOT "Retired"
                AND (SELECT "Ready" FROM source)
                AND EXISTS (SELECT 1 FROM "Journal" WHERE "Instance" = {actor} AND "Partition" = {partition}
                    AND "Position" = {position} AND "Revision" = -1 AND "Entries" = '["delete"]')
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(BindCommitSource(db, update), token);
    }

    internal override Task BindOwnerModeAsync(KernelDb db, string expected, Func<FormattableString, FormattableString>? bindSource,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(BindOwnerSource($"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            UPDATE /*direct*/"FoundationScheduleOwnerMode" SET "ScheduleActor" = {expected}
            WHERE "Singleton" = 1 AND "ScheduleActor" IS NULL AND EXISTS (SELECT 1 FROM source WHERE "SourceReady")
            """, bindSource), token);

    internal override Task<OwnerMode> ReadOwnerModeAsync(KernelDb db, Func<FormattableString, FormattableString>? bindSource,
        CancellationToken token) =>
        db.Database.SqlQuery<OwnerMode>(BindOwnerSource($"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            SELECT source."SourceReady", mode."Singleton", mode."ScheduleActor"
            FROM source LEFT JOIN /*direct*/"FoundationScheduleOwnerMode" mode ON source."SourceReady" AND mode."Singleton" = 1
            """, bindSource)).SingleAsync(token);

    private protected FormattableString BindCommitSource(KernelDb db, FormattableString query) =>
        BindLineageSource(db, query.Format.Replace("/*lineage-table*/", LineageTable, StringComparison.Ordinal), query);

    private FormattableString BindOwnerSource(FormattableString query, Func<FormattableString, FormattableString>? bindSource)
    {
        var format = query.Format.Replace("/*direct*/", Direct, StringComparison.Ordinal);
        return RootScheduleInventory.Bind(FormattableStringFactory.Create(format, query.GetArguments()), bindSource);
    }
}

/// <summary>
/// The PostgreSQL schedule statements: the shared text, ONLY on the lineage and owner mode tables, the pinned store marker as the
/// lineage source, and children from a text array.
/// </summary>
internal sealed class PostgresRootScheduleStatements : CommonRootScheduleStatements
{
    internal static readonly PostgresRootScheduleStatements Instance = new();

    private PostgresRootScheduleStatements() { }

    internal override string LineageTable => "ONLY \"" + RootScheduleLineage.Table + "\"";

    private protected override string Direct => "ONLY ";

    internal override Task<int> InsertLineageChildrenAsync(KernelDb db, string tenant, string rootReference, string[] childReferences,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(BindCommitSource(db, $"""
            WITH source AS MATERIALIZED (/*lineage-source*/)
            INSERT INTO "FoundationScheduleLineage" ("Tenant", "Reference", "RootReference", "Retired")
            SELECT {tenant}, reference, {rootReference}, false FROM unnest({childReferences}::text[]) AS children(reference), source
            WHERE source."Ready"
            """), token);

    private protected override FormattableString BindLineageSource(KernelDb db, string format, FormattableString query)
    {
        var marker = db.RootCommitMarker ?? throw new StoreFormatException("The PostgreSQL lineage owner has no pinned store.");
        var source = $$"""
            SELECT EXISTS (
                SELECT 1 FROM pg_catalog.pg_class marker
                JOIN pg_catalog.pg_class lineage ON lineage.oid = pg_catalog.to_regclass('"FoundationScheduleLineage"')
                    AND lineage.relnamespace = marker.relnamespace
                JOIN pg_catalog.pg_class journal ON journal.oid = pg_catalog.to_regclass('"Journal"')
                    AND journal.relnamespace = marker.relnamespace
                WHERE marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"') AND marker.oid::bigint = {{{query.ArgumentCount}}})
            AS "Ready"
            """;
        return FormattableStringFactory.Create(format.Replace("/*lineage-source*/", source, StringComparison.Ordinal),
            [.. query.GetArguments(), (long)marker]);
    }
}

/// <summary>
/// The SQLite schedule statements: the shared text, the plain lineage and owner mode tables, a ready source inside the shipped
/// root runtime, and children from a JSON array.
/// </summary>
internal sealed class SqliteRootScheduleStatements : CommonRootScheduleStatements
{
    internal static readonly SqliteRootScheduleStatements Instance = new();

    private SqliteRootScheduleStatements() { }

    internal override string LineageTable => "\"" + RootScheduleLineage.Table + "\"";

    private protected override string Direct => "";

    internal override Task<int> InsertLineageChildrenAsync(KernelDb db, string tenant, string rootReference, string[] childReferences,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(BindCommitSource(db, $"""
            WITH source AS MATERIALIZED (/*lineage-source*/)
            INSERT INTO "FoundationScheduleLineage" ("Tenant", "Reference", "RootReference", "Retired")
            SELECT {tenant}, value, {rootReference}, false FROM json_each({DurableKeyJson.Write(childReferences)}), source
            WHERE source."Ready"
            """), token);

    // Only the shipped root runtime owns schedule lineage on SQLite; outside it the store has no commit source to prove.
    private protected override FormattableString BindLineageSource(KernelDb db, string format, FormattableString query) =>
        db.UsesSqliteRootRuntime
            ? FormattableStringFactory.Create(format.Replace("/*lineage-source*/", """SELECT true AS "Ready" """,
                StringComparison.Ordinal), query.GetArguments())
            : throw new StoreFormatException("The SQLite lineage owner has no shipped root runtime.");
}
