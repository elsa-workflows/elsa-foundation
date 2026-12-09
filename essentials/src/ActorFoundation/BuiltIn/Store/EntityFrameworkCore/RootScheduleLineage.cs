using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>Occurrence membership begins with an actor's durable birth and settles with its retirement tombstone.</summary>
internal static class RootScheduleLineage
{
    internal const string Table = "FoundationScheduleLineage";
    internal const string CohortIndex = "IX_FoundationScheduleLineage_Cohort";

    internal const string IndexedColumns = """
        ("Tenant", "RootReference", "Retired")
        """;

    internal const string PostgresLock = """LOCK TABLE ONLY "FoundationScheduleLineage" IN ROW EXCLUSIVE MODE""";

    internal static string PhysicalTable(KernelDb db) => RootScheduleStatements.For(db).LineageTable;

    internal static string Columns(bool sqlite)
    {
        var text = sqlite ? "TEXT" : """text COLLATE "C" """;
        var boolean = sqlite ? "INTEGER" : "boolean";
        var provesBoolean = sqlite ? """CHECK ("Retired" IN (0, 1))""" : "";
        return $$"""
            "Tenant" {{text}} NOT NULL,
            "Reference" {{text}} NOT NULL PRIMARY KEY REFERENCES "FoundationRootBirths" ("Reference"),
            "RootReference" {{text}} NOT NULL REFERENCES "FoundationRootBirths" ("Reference"),
            "Retired" {{boolean}} NOT NULL {{provesBoolean}}
            """;
    }

    internal static async Task InstallPostgresAsync(KernelDb db, CancellationToken token)
    {
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE TABLE IF NOT EXISTS "{Table}" ({Columns(sqlite: false)}) USING heap;
            {PostgresLock};
            CREATE INDEX IF NOT EXISTS "{CohortIndex}" ON "{Table}" {IndexedColumns};
            """, token);
        await RequirePostgresDefinitionsAsync(db, token);
    }

    internal static async Task RequirePostgresDefinitionsAsync(KernelDb db, CancellationToken token)
    {
        var ready = await db.Database.SqlQueryRaw<bool>($"""
            SELECT {PostgresReady("marker.oid")} AS "Value"
            FROM pg_catalog.pg_class marker WHERE marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"')
            """).SingleAsync(token);
        if (!ready) throw new StoreFormatException("The PostgreSQL schedule lineage definitions are incomplete.");
    }

    // markerOid is an expression over the caller's scope, such as "marker.oid"; aliases here must not shadow it.
    internal static string PostgresReady(string markerOid) => $$"""
        EXISTS (
            SELECT 1 FROM pg_catalog.pg_class lineage
            JOIN pg_catalog.pg_class bound ON bound.oid = {{markerOid}} AND bound.relnamespace = lineage.relnamespace
            JOIN pg_catalog.pg_class births ON births.oid = pg_catalog.to_regclass('"FoundationRootBirths"')
                AND births.relnamespace = lineage.relnamespace
            JOIN pg_catalog.pg_am heap ON heap.oid = lineage.relam AND heap.amname = 'heap' AND heap.amtype = 't'
            WHERE lineage.oid = pg_catalog.to_regclass('"FoundationScheduleLineage"') AND lineage.relkind = 'r'
                AND lineage.relpersistence = 'p' AND NOT lineage.relispartition
                AND NOT lineage.relrowsecurity AND NOT lineage.relforcerowsecurity
                AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_trigger t WHERE t.tgrelid = lineage.oid AND NOT t.tgisinternal)
                AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_rewrite r WHERE r.ev_class = lineage.oid)
                AND NOT EXISTS (SELECT 1 FROM pg_catalog.pg_inherits i WHERE i.inhrelid = lineage.oid OR i.inhparent = lineage.oid)
                AND (SELECT array_agg(attribute.attname::text ORDER BY attribute.attnum)
                    FROM pg_catalog.pg_attribute attribute
                    WHERE attribute.attrelid = lineage.oid AND attribute.attnum BETWEEN 1 AND 4
                        AND NOT attribute.attisdropped AND attribute.attnotnull
                        AND (attribute.attnum < 4 AND attribute.atttypid = 'pg_catalog.text'::regtype
                            AND attribute.attcollation = pg_catalog.to_regcollation('pg_catalog."C"')
                            OR attribute.attnum = 4 AND attribute.atttypid = 'pg_catalog.bool'::regtype)
                    ) = ARRAY['Tenant', 'Reference', 'RootReference', 'Retired']
                AND (SELECT count(DISTINCT (shape.contype, shape.conkey)) FROM pg_catalog.pg_constraint shape
                    WHERE shape.conrelid = lineage.oid AND shape.convalidated AND NOT shape.condeferrable AND (
                        shape.contype = 'p' AND shape.conkey = ARRAY[2]::smallint[]
                        OR shape.contype = 'f' AND shape.conkey IN (ARRAY[2]::smallint[], ARRAY[3]::smallint[])
                            AND shape.confrelid = births.oid AND shape.confkey = ARRAY[1]::smallint[]
                            AND shape.confdeltype = 'a')) = 3
                AND EXISTS (
                    SELECT 1 FROM pg_catalog.pg_index indexed
                    JOIN pg_catalog.pg_class candidate ON candidate.oid = indexed.indexrelid AND candidate.relnamespace = lineage.relnamespace
                    JOIN pg_catalog.pg_am method ON method.oid = candidate.relam AND method.amname = 'btree'
                    WHERE indexed.indrelid = lineage.oid AND candidate.relname = 'IX_FoundationScheduleLineage_Cohort'
                        AND indexed.indisvalid AND indexed.indisready AND indexed.indpred IS NULL AND indexed.indexprs IS NULL
                        AND indexed.indkey::text = '1 3 4' AND indexed.indoption::text = '0 0 0'
                        AND indexed.indcollation[0] = pg_catalog.to_regcollation('pg_catalog."C"')
                        AND indexed.indcollation[1] = indexed.indcollation[0] AND indexed.indcollation[2] = 0
                        AND ARRAY(SELECT classes.opcname::text FROM unnest(indexed.indclass) WITH ORDINALITY entries(oid, position)
                            JOIN pg_catalog.pg_opclass classes ON classes.oid = entries.oid
                                AND classes.opcnamespace = 'pg_catalog'::regnamespace ORDER BY entries.position)
                            = ARRAY['text_ops', 'text_ops', 'bool_ops']))
        """;

    internal static async Task<bool> BindChildrenAsync(KernelDb db, string tenant, string parentReference,
        string[] childReferences, CancellationToken token)
    {
        // Root children share their parent's partition even when detached. The owner fence covers the parent
        // checkpoint, the queued creators, and every child added to the cohort.
        var parent = await ReadMemberAsync(db, tenant, parentReference, token);
        if (parent is null) return true;
        if (parent.Retired != false) return false;

        RequireSqliteLineageOwner(db);
        return await RootScheduleStatements.For(db).InsertLineageChildrenAsync(db, tenant, parent.RootReference!, childReferences, token) ==
            childReferences.Length;
    }

    internal static async Task<bool> MarkRetiredAsync(KernelDb db, string tenant, string reference, string actor, int partition,
        long position, CancellationToken token)
    {
        var member = await ReadMemberAsync(db, tenant, reference, token);
        if (member is null) return true;
        if (member.Retired != false) return false;

        RequireSqliteLineageOwner(db);
        return await RootScheduleStatements.For(db).RetireLineageMemberAsync(db, tenant, reference, actor, partition, position, token) == 1;
    }

    private static async Task<RootScheduleStatements.LineageMember?> ReadMemberAsync(KernelDb db, string tenant, string reference,
        CancellationToken token)
    {
        RequireSqliteLineageOwner(db);
        var member = await RootScheduleStatements.For(db).ReadLineageMemberAsync(db, reference, token);
        if (!member.SourceReady || member.RootReference is not null && member.Tenant != tenant)
            throw new StoreFormatException("The owned schedule lineage source does not match its actor.");
        return member.RootReference is null ? null : member;
    }

    // Only the shipped root runtime owns schedule lineage on SQLite; outside it the store has no commit source to prove.
    private static void RequireSqliteLineageOwner(KernelDb db)
    {
        if (db.Database.IsSqlite() && !db.UsesSqliteRootRuntime)
            throw new StoreFormatException("The SQLite lineage owner has no shipped root runtime.");
    }

    internal const string RootMembershipProof = """
            AND EXISTS (SELECT 1 FROM /*lineage-table*/
                WHERE "Tenant" = birth."Tenant" AND "Reference" = birth."Reference"
                    AND "RootReference" = birth."Reference" AND "Retired")
            AND NOT EXISTS (SELECT 1 FROM /*lineage-table*/
                WHERE "Tenant" = birth."Tenant" AND "RootReference" = birth."Reference" AND NOT "Retired")
            """;
}
