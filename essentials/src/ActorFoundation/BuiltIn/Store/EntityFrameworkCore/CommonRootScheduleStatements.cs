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
        db.Database.ExecuteSqlInterpolatedAsync(BindOwnerSource(db.UsesMigrations ? (FormattableString)$"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            UPDATE /*direct*/"FoundationScheduleOwnerMode" SET "ScheduleActor" = {expected}, "WorkerTenant" = {db.WorkerTenant}
            WHERE "Singleton" = 1 AND "ScheduleActor" IS NULL AND "WorkerTenant" IS NULL AND EXISTS (SELECT 1 FROM source WHERE "SourceReady")
            """ : $"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            UPDATE /*direct*/"FoundationScheduleOwnerMode" SET "ScheduleActor" = {expected}
            WHERE "Singleton" = 1 AND "ScheduleActor" IS NULL AND EXISTS (SELECT 1 FROM source WHERE "SourceReady")
            """, bindSource), token);

    internal override Task<OwnerMode> ReadOwnerModeAsync(KernelDb db, Func<FormattableString, FormattableString>? bindSource,
        CancellationToken token) =>
        db.Database.SqlQuery<OwnerMode>(BindOwnerSource(db.UsesMigrations ? (FormattableString)$"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            SELECT source."SourceReady", mode."Singleton", mode."ScheduleActor", mode."WorkerTenant"
            FROM source LEFT JOIN /*direct*/"FoundationScheduleOwnerMode" mode ON source."SourceReady" AND mode."Singleton" = 1
            """ : $"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            SELECT source."SourceReady", mode."Singleton", mode."ScheduleActor", CAST(NULL AS TEXT) AS "WorkerTenant"
            FROM source LEFT JOIN /*direct*/"FoundationScheduleOwnerMode" mode ON source."SourceReady" AND mode."Singleton" = 1
            """, bindSource)).SingleAsync(token);

    private const string Projection = """
        schedule."Key", schedule."Definition", schedule."Reference", schedule."ActorType", birth."Tenant" AS "BirthTenant",
        birth."Actor" AS "BirthActor", birth."Partition" AS "BirthPartition", birth."Creation" AS "BirthCreation", birth."Creator" AS "BirthCreator"
        """;

    internal override Task<InventoryRow> FindRootAsync(KernelDb db, string tenant, string key,
        Func<FormattableString, FormattableString>? bindSource, CancellationToken token)
    {
        FormattableString query = FormattableStringFactory.Create($$"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            SELECT source."SourceReady", {{Projection}}
            FROM source
            LEFT JOIN "FoundationScheduleRoots" schedule
                ON source."SourceReady" AND schedule."Tenant" = {0} AND schedule."Key" = {1}
            LEFT JOIN "FoundationRootBirths" birth ON birth."Reference" = schedule."Reference"
            """, tenant, key);
        return db.Database.SqlQuery<InventoryRow>(RootScheduleInventory.Bind(query, bindSource)).SingleAsync(token);
    }

    internal override Task<List<InventoryRow>> ListRootsAsync(KernelDb db, string tenant, string definition, string firstKey, int take,
        Func<FormattableString, FormattableString>? bindSource, CancellationToken token)
    {
        FormattableString query = FormattableStringFactory.Create($$"""
            WITH source AS MATERIALIZED (/*schedule-source*/), page AS MATERIALIZED (
                SELECT {{Projection}}
                FROM "FoundationScheduleRoots" schedule
                LEFT JOIN "FoundationRootBirths" birth ON birth."Reference" = schedule."Reference"
                WHERE (SELECT "SourceReady" FROM source) AND schedule."Tenant" = {0} AND schedule."Definition" = {1}
                    AND schedule."Key" > {2}
                ORDER BY schedule."Key" LIMIT {3}
            )
            SELECT source."SourceReady", page.* FROM source LEFT JOIN page ON true ORDER BY page."Key"
            """, tenant, definition, firstKey, take);
        return db.Database.SqlQuery<InventoryRow>(RootScheduleInventory.Bind(query, bindSource)).ToListAsync(token);
    }

    internal override Task<RootScheduleControls.Watermark> ReadControlAsync(KernelDb db, string tenant, string key,
        Func<FormattableString, FormattableString>? bindSource, CancellationToken token)
    {
        FormattableString read = $"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            SELECT source."SourceReady", c."Tenant", c."Key", c."Definition", c."ActorType",
                c."Revision", c."Kind", c."Fingerprint", c."Reference"
            FROM source LEFT JOIN "FoundationScheduleControls" c
                ON source."SourceReady" AND c."Tenant" = {tenant} AND c."Key" = {key}
            """;
        return db.Database.SqlQuery<RootScheduleControls.Watermark>(RootScheduleInventory.Bind(read, bindSource)).SingleAsync(token);
    }

    internal override Task<int> InsertControlAsync(KernelDb db, string tenant, string actorType, ScheduleControlIntent intent,
        string fingerprint, string? reference, Func<FormattableString, FormattableString>? bindSource, CancellationToken token)
    {
        FormattableString write = $"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            INSERT INTO "FoundationScheduleControls" ("Tenant", "Key", "Definition", "ActorType", "Revision", "Kind", "Fingerprint", "Reference")
            SELECT {tenant}, {intent.Key.Key}, {intent.Key.Definition}, {actorType}, {intent.Revision}, {intent.KindName}, {fingerprint}, {reference}
            FROM source WHERE source."SourceReady"
            ON CONFLICT ("Tenant", "Key") DO NOTHING
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(RootScheduleInventory.Bind(write, bindSource), token);
    }

    internal override Task<int> AdvanceControlAsync(KernelDb db, string tenant, string actorType, ScheduleControlIntent intent,
        string fingerprint, string? reference, RootScheduleControls.Watermark prior, Func<FormattableString, FormattableString>? bindSource,
        CancellationToken token)
    {
        FormattableString write = $"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            UPDATE "FoundationScheduleControls" SET "Revision" = {intent.Revision}, "Kind" = {intent.KindName},
                "Fingerprint" = {fingerprint}, "Reference" = {reference}
            WHERE (SELECT "SourceReady" FROM source) AND "Tenant" = {tenant} AND "Key" = {intent.Key.Key}
                AND "Definition" = {intent.Key.Definition} AND "ActorType" = {actorType}
                AND "Revision" = {prior.Revision} AND "Revision" < {intent.Revision} AND "Kind" = {prior.Kind}
                AND "Fingerprint" = {prior.Fingerprint} AND coalesce("Reference", '') = {prior.Reference ?? ""}
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(RootScheduleInventory.Bind(write, bindSource), token);
    }

    internal override Task<OccurrenceBirth> ReadOccurrenceBirthAsync(KernelDb db, string reference, bool confirmRetirement,
        Func<FormattableString, FormattableString>? bindSource, CancellationToken token)
    {
        var retirement = confirmRetirement ? """
            birth."Reference" IS NOT NULL AND EXISTS (
                SELECT 1 FROM "Instances" instance
                JOIN "Journal" tombstone ON tombstone."Instance" = instance."Id"
                    AND tombstone."Partition" = instance."Partition" AND tombstone."Revision" = -1
                WHERE instance."Id" = birth."Actor" AND instance."Partition" = birth."Partition"
                    AND instance."FoundationTenant" = birth."Tenant" AND instance."FoundationReference" = birth."Reference"
                    AND instance."Retired" AND tombstone."Entries" = '["delete"]')
            """ + (db.UsesRootScheduleLineage ? "\n" + RootScheduleLineage.RootMembershipProof : "") : "false";
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*schedule-source*/)
            SELECT source."SourceReady", birth."Reference", birth."Tenant", birth."Actor", birth."Partition",
                birth."Creation", birth."Creator", birth."Fingerprint", /*lineage-receipt*/ AS "HasLineage",
                /*retirement-proof*/ AS "Retired"
            FROM source LEFT JOIN "FoundationRootBirths" birth ON source."SourceReady" AND birth."Reference" = {reference}
            """;
        query = FormattableStringFactory.Create(query.Format
            .Replace("/*lineage-receipt*/", db.UsesRootScheduleLineage ? """
                EXISTS (SELECT 1 FROM /*lineage-table*/ lineage WHERE lineage."Reference" = birth."Reference"
                    AND lineage."Tenant" = birth."Tenant" AND lineage."RootReference" = birth."Reference")
                """ : "true", StringComparison.Ordinal)
            .Replace("/*retirement-proof*/", retirement, StringComparison.Ordinal)
            .Replace("/*lineage-table*/", LineageTable, StringComparison.Ordinal), query.GetArguments());
        return db.Database.SqlQuery<OccurrenceBirth>(RootScheduleInventory.Bind(query, bindSource)).SingleAsync(token);
    }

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

    // Its callers refuse a store outside the shipped root runtime (RootScheduleLineage), so the commit source is ready.
    private protected override FormattableString BindLineageSource(KernelDb db, string format, FormattableString query) =>
        FormattableStringFactory.Create(format.Replace("/*lineage-source*/", """SELECT true AS "Ready" """,
            StringComparison.Ordinal), query.GetArguments());
}
