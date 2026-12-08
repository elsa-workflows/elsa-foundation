using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The Park inbox query PostgreSQL and SQLite share. Each engine supplies its relations, source check, page, collation,
/// clock and definitions stamp, and reads the query in its own snapshot.
/// </summary>
internal abstract class CommonParkInboxStatements : ParkInboxStatements
{
    private protected abstract string PhysicalRelation { get; }
    private protected abstract string MarkerNamespace { get; }
    private protected abstract string MarkerJoin { get; }
    private protected abstract string SourceReady { get; }
    private protected abstract string ParkedPins(KernelDb db);
    private protected abstract string Page(KernelDb db);
    private protected abstract string HeaderLength { get; }
    private protected abstract string SortCollation { get; }
    private protected abstract string ReadClock { get; }
    private protected abstract string AddStamp(string sql);

    private protected FormattableString Statement(KernelDb db, string tenant, string reference, FoundationParkMark mark,
        long afterRevision, ParkPageCursor after, int limit)
    {
        var expected = db.RequiredFormat;
        FormattableString query = $"""
            WITH marker AS (
                SELECT v."StoreSchema", v."MessageProtocol", v."JournalCodec" /*marker-namespace*/
                FROM /*physical-relation*/ "KernelStoreVersions" v /*marker-join*/ WHERE v."Id" = {StoreVersionEntity.MarkerId}
            ), source AS (SELECT /*source-ready*/ AS "Ready"), boundary AS (
                SELECT {after.Seq} AS "Sequence", {after.Key.Id ?? ""} AS "Id", {after.Key.Scope} AS "Scope", {limit} AS "Limit"
            ), parked AS (
                SELECT b."Actor", b."Partition", i."Revision" /*parked-pins*/
                FROM /*physical-relation*/ "FoundationRootBirths" b JOIN /*physical-relation*/ "Instances" i
                    ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."FoundationReference" = b."Reference" AND i."FoundationTenant" = b."Tenant"
                WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1 AND NOT i."Retired"
                    AND i."Status" = {(int)InstanceStatus.Faulted}
                    AND i."FoundationParkAt" = {mark.At} AND i."FoundationParkRevision" = {mark.Revision}
                    AND ({afterRevision} = 0 OR i."Revision" = {afterRevision})
                    AND (SELECT "Ready" FROM source) AND EXISTS (SELECT 1 FROM marker
                        WHERE "StoreSchema" = {expected.StoreSchema} AND "MessageProtocol" = {expected.MessageProtocol}
                            AND "JournalCodec" = {expected.JournalCodec})
            ), page AS (
                /*page*/
            )
            SELECT (SELECT "Ready" FROM source) AS "SourceReady", (SELECT "Revision" FROM parked) AS "ParkCheckpoint",
                /*read-clock*/ AS "AsOf", marker."StoreSchema", marker."MessageProtocol", marker."JournalCodec",
                /*definitions-stamp*/ AS "DefinitionStamp", page.*
            FROM (SELECT 1) stamp LEFT JOIN marker ON true LEFT JOIN page ON true
            ORDER BY page."Sequence", page."Id" /*sort-collation*/, page."Scope"
            """;
        var sql = query.Format
            .Replace("/*physical-relation*/", PhysicalRelation, StringComparison.Ordinal)
            .Replace("/*marker-namespace*/", MarkerNamespace, StringComparison.Ordinal)
            .Replace("/*marker-join*/", MarkerJoin, StringComparison.Ordinal)
            .Replace("/*source-ready*/", SourceReady, StringComparison.Ordinal)
            .Replace("/*parked-pins*/", ParkedPins(db), StringComparison.Ordinal)
            .Replace("/*page*/", Page(db), StringComparison.Ordinal)
            .Replace("/*header-length*/", HeaderLength, StringComparison.Ordinal)
            .Replace("/*sort-collation*/", SortCollation, StringComparison.Ordinal)
            .Replace("/*read-clock*/", ReadClock, StringComparison.Ordinal);
        return FormattableStringFactory.Create(AddStamp(sql), query.GetArguments());
    }

    private protected static Task<List<ParkInboxProjection>> SampleAsync(KernelDb db, FormattableString statement,
        CancellationToken token) => db.Database.SqlQuery<ParkInboxProjection>(statement).ToListAsync(token);

    private protected static readonly string ProjectionSql = $"""
        m."Seq" AS "Sequence", m."Id", m."InboxScope" AS "Scope", m."Kind", m."Due", m."Attempts",
            m."FoundationKeptBy" AS "Reason",
            CASE WHEN m."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND /*header-length*/ <= {MaxRootInboxHeaderBytes}
                THEN m."Start" END AS "Header", m."ReplyTo" IS NOT NULL AS "HasReply"
        """;

    private protected const string After = """
        m."Seq" >= b."Sequence"
        AND (m."Seq", m."Id" /*sort-collation*/, m."InboxScope") > (b."Sequence", b."Id", b."Scope")
        """;

}

/// <summary>The PostgreSQL Park inbox: physical relations in the marker schema, one statement with the definitions stamp.</summary>
internal sealed class PostgresParkInboxStatements : CommonParkInboxStatements
{
    internal static readonly PostgresParkInboxStatements Instance = new();

    private PostgresParkInboxStatements() { }

    internal override async Task<T> ReadAsync<T>(KernelDb db, string tenant, string reference, FoundationParkMark mark,
        long afterRevision, ParkPageCursor after, int limit, Func<List<ParkInboxProjection>, long, T> build, CancellationToken token)
    {
        var statement = Statement(db, tenant, reference, mark, afterRevision, after, limit);
        List<ParkInboxProjection> rows;
        try { rows = await SampleAsync(db, statement, token); }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        { throw new StoreFormatException("The root Park inbox has an unreadable schema.", error); }

        var first = rows[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec, first.DefinitionStamp);
        if (!first.SourceReady) throw new StoreFormatException("The root Park inbox requires its source tables in the marker schema.");
        return build(rows, first.AsOf);
    }

    private protected override string PhysicalRelation => "ONLY";
    private protected override string MarkerNamespace => ", c.relnamespace";
    private protected override string MarkerJoin => "JOIN pg_catalog.pg_class c ON c.oid = v.tableoid AND c.relkind = 'r' AND c.relpersistence = 'p'";
    private protected override string SourceReady => """
                EXISTS (SELECT 1 FROM marker m WHERE 3 = (SELECT count(*) FROM pg_catalog.pg_class c
                    WHERE c.oid IN (to_regclass('"FoundationRootBirths"'), to_regclass('"Instances"'), to_regclass('"Messages"'))
                        AND c.relnamespace = m.relnamespace AND c.relkind = 'r' AND c.relpersistence = 'p'))
                """;
    private protected override string ParkedPins(KernelDb db) =>
        RecordsConsumedRootJob(db) ? """, i."FoundationParkJobResult" AS "JobResult" """ : "";
    private protected override string Page(KernelDb db) => ReadPage(db);
    private protected override string HeaderLength => """octet_length(m."Start")""";
    private protected override string SortCollation => "COLLATE \"C\"";
    private protected override string ReadClock => "floor(extract(epoch from statement_timestamp()) * 1000)::bigint";
    private protected override string AddStamp(string sql) => StoreDefinitionsRevision.AddPostgresStampSql(sql, only: true);

    private static string ReadPage(KernelDb db)
    {
        var scope = ParkInputPredicate(db, """m."InboxScope" """.TrimEnd());
        // The partial index orders by kept reason before sequence. Seek each reason independently, then merge the
        // two bounded streams with the exact creator and recorded-result rows that sit outside the ordinary scopes.
        var page = $"""
            SELECT q.*
            FROM parked p CROSS JOIN boundary b
            CROSS JOIN (VALUES (0::smallint), (1::smallint)) reason("Value")
            CROSS JOIN LATERAL (
                SELECT {ProjectionSql}
                FROM ONLY "Messages" m
                WHERE m."Partition" = p."Partition" AND m."Target" COLLATE "C" = p."Actor"
                    AND {scope} AND m."EventMatch" IS NULL AND m."Done" AND m."FoundationKeptBy" IN (0, 1)
                    AND m."FoundationKeptBy" = reason."Value" AND {After}
                ORDER BY m."Seq", m."Id" COLLATE "C", m."InboxScope" LIMIT b."Limit"
            ) q
            """;
        var pins = new List<string>();
        if (db.UsesRootChildren)
            pins.Add($"""('root:' || p."Actor", 0::bigint, '{Kinds.Start}')""");
        if (RecordsConsumedRootJob(db))
            pins.Add($"""(p."JobResult", {RootTimedJobScope}::bigint, '{Kinds.JobFinished}')""");
        if (pins.Count > 0)
            page += $"""

                UNION ALL
                SELECT {ProjectionSql}
                FROM parked p CROSS JOIN boundary b
                CROSS JOIN LATERAL (VALUES {string.Join(", ", pins)}) pin("Id", "Scope", "Kind")
                JOIN ONLY "Messages" m ON m."Id" = pin."Id" AND m."InboxScope" = pin."Scope" AND m."Kind" = pin."Kind"
                    AND m."Partition" = p."Partition" AND m."Target" = p."Actor"
                WHERE m."EventMatch" IS NULL AND m."Done" AND m."FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
                    AND {After}
                """;
        if (db.UsesRootPagedPublicEvents)
            page += $"""

                UNION ALL
                SELECT {ProjectionSql}
                FROM parked p CROSS JOIN boundary b
                JOIN ONLY "Messages" m ON m."Partition" = p."Partition" AND m."Target" = p."Actor"
                    AND m."InboxScope" = {RootPublicEventTicket.Scope} AND m."Kind" = '{Kinds.Publish}'
                WHERE m."EventMatch" IS NULL AND m."Done" AND m."FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
                    AND {After}
                """;
        return $"""
            SELECT * FROM ({page}) kept
            ORDER BY kept."Sequence", kept."Id" COLLATE "C", kept."Scope" LIMIT (SELECT "Limit" FROM boundary)
            """;
    }
}

/// <summary>The SQLite Park inbox: one pinned WAL snapshot whose clock is the read time.</summary>
internal sealed class SqliteParkInboxStatements : CommonParkInboxStatements
{
    internal static readonly SqliteParkInboxStatements Instance = new();

    private SqliteParkInboxStatements() { }

    internal override Task<T> ReadAsync<T>(KernelDb db, string tenant, string reference, FoundationParkMark mark,
        long afterRevision, ParkPageCursor after, int limit, Func<List<ParkInboxProjection>, long, T> build, CancellationToken token)
    {
        var statement = Statement(db, tenant, reference, mark, afterRevision, after, limit);
        return ReadSqliteRootSnapshotAsync(db, async at => build(await SampleAsync(db, statement, token), at), token);
    }

    private protected override string PhysicalRelation => "";
    private protected override string MarkerNamespace => "";
    private protected override string MarkerJoin => "";
    private protected override string SourceReady => "true";
    private protected override string ParkedPins(KernelDb db) => "";
    private protected override string Page(KernelDb db) => SqlitePage;
    private protected override string HeaderLength => """length(CAST(m."Start" AS BLOB))""";
    private protected override string SortCollation => "COLLATE BINARY";
    private protected override string ReadClock => "0";
    private protected override string AddStamp(string sql) => sql.Replace("/*definitions-stamp*/", "NULL", StringComparison.Ordinal);

    private static readonly string SqlitePage = $"""
        SELECT {ProjectionSql}
        FROM parked p JOIN "Messages" m ON m."Partition" = p."Partition" AND m."Target" = p."Actor"
        CROSS JOIN boundary b
        WHERE m."EventMatch" IS NULL AND m."Done" AND m."FoundationKeptBy" IS NOT NULL AND m."FoundationKeptBy" IN (0, 1)
            AND {After}
        ORDER BY m."Seq", m."Id" /*sort-collation*/, m."InboxScope" LIMIT (SELECT "Limit" FROM boundary)
        """;

}
