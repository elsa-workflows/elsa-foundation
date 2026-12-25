using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The workflow history statements for one engine (#6350 step 3): the history page read, the row sources of
/// the history writer. The page read reads the page and the clock in one
/// snapshot and owns its engine's version check.
/// </summary>
internal abstract class WorkflowHistoryStatements
{
    internal static WorkflowHistoryStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresWorkflowHistoryStatements.Instance
        : db.Database.IsSqlite() ? SqliteWorkflowHistoryStatements.Instance
        : throw new NotSupportedException("Workflow history has no statements for this database engine.");

    /// <summary>
    /// Up to <paramref name="limit"/> history rows of the tenant's roots of <paramref name="type"/>, newest first, after the
    /// <paramref name="afterTime"/> and <paramref name="afterRef"/> cursor, with the read time.
    /// </summary>
    internal abstract Task<RootWorkflowHistoryPage> ReadPageAsync(KernelDb db, string tenant, string type, string? definition,
        int? status, long? from, long? to, long? afterTime, string? afterRef, int limit, CancellationToken token);

    /// <summary>A derived table <paramref name="alias"/> over the JSON array of row arrays in parameter {0}, its columns named.</summary>
    internal abstract string JsonRows(string alias, (string Name, string Type)[] columns);

    /// <summary>
    /// The sequenced journal ranges of the rows in <paramref name="rows"/>, recorded at this engine's millisecond clock
    /// (<see cref="EfStore.SequencedJournalRanges"/>).
    /// </summary>
    internal abstract string JournalRanges(string rows);

    /// <summary>Whether <paramref name="error"/> says a relation or function the history page read names does not exist.</summary>
    internal abstract bool IsMissingProjection(Exception error);
}

/// <summary>The PostgreSQL workflow history page: one statement with the store marker, history format and trigger check.</summary>
internal sealed class PostgresWorkflowHistoryStatements : WorkflowHistoryStatements
{
    internal static readonly PostgresWorkflowHistoryStatements Instance = new();

    private PostgresWorkflowHistoryStatements() { }

    internal override bool IsMissingProjection(Exception error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedFunction };

    internal override async Task<RootWorkflowHistoryPage> ReadPageAsync(KernelDb db, string tenant, string type, string? definition,
        int? status, long? from, long? to, long? afterTime, string? afterRef, int limit, CancellationToken token)
    {
        var expected = db.RequiredFormat;
        var projectionVersion = WorkflowHistoryVersion();
        var encodedType = EncodeListFilter(DurableKeyJson.Write(type));
        var encodedDefinition = definition is null ? null : EncodeListFilter(DurableKeyJson.Write(new KeyValuePair<string, string>("definition", definition)));
        var rows = await db.Database.SqlQuery<RootWorkflowHistoryRow>(WithHistoryFormat(projectionVersion, $"""
            WITH kernel AS (
                SELECT "StoreSchema", "MessageProtocol", "JournalCodec" FROM "elsa_engine_store_version" WHERE "Id" = {StoreVersionEntity.MarkerId}
            ), format AS (
                /*history-format*/
            ), page AS (
                SELECT l."Reference", l."Status", l."Header", h."UpdatedAt"
                FROM "FoundationWorkflowHistory" h JOIN "elsa_engine_actor_list" l USING ("Tenant", "Reference")
                WHERE h."Tenant" = {tenant}
                    AND EXISTS (SELECT 1 FROM format WHERE "Version" = {projectionVersion})
                    AND EXISTS (SELECT 1 FROM kernel WHERE "StoreSchema" = {expected.StoreSchema}
                        AND "MessageProtocol" = {expected.MessageProtocol} AND "JournalCodec" = {expected.JournalCodec})
                    AND l."Type" = {encodedType}::jsonb
                    AND ({encodedDefinition}::text IS NULL OR EXISTS (SELECT 1 FROM jsonb_array_elements(l."Labels") label(entry)
                        WHERE label.entry = {encodedDefinition}::jsonb))
                    AND ({status}::integer IS NULL OR l."Status" = {status})
                    AND ({from}::bigint IS NULL OR h."UpdatedAt" >= {from})
                    AND ({to}::bigint IS NULL OR h."UpdatedAt" <= {to})
                    AND ({afterTime}::bigint IS NULL OR h."UpdatedAt" < {afterTime} OR
                        h."UpdatedAt" = {afterTime} AND h."Reference" > {afterRef})
                ORDER BY h."UpdatedAt" DESC, h."Reference" LIMIT {limit}
            )
            SELECT page.*, kernel.*, (SELECT "Version" FROM format) AS "Version",
                floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
            FROM (VALUES (1)) stamp(id) LEFT JOIN page ON true LEFT JOIN kernel ON true
            ORDER BY page."UpdatedAt" DESC, page."Reference" COLLATE "C"
            """)).ToListAsync(token);
        var first = rows[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec);
        RequireHistoryVersion(first.Version, projectionVersion);
        var items = rows.Where(row => row.Reference is not null).Select(row =>
        {
            var definition = DurableKeyJson.Read<RootHeader>(row.Header!).Labels.FirstOrDefault(label => label.Key == "definition").Value;
            return new RootWorkflowHistoryItem(row.Reference!, (InstanceStatus)row.Status!.Value, definition, row.UpdatedAt!.Value);
        }).ToArray();
        return new(items, first.AsOf);
    }

    // The store marker covers the history of a store that the migrations create. The other formats keep a version of its own.
    private static FormattableString WithHistoryFormat(int version, FormattableString query) =>
        System.Runtime.CompilerServices.FormattableStringFactory.Create(query.Format.Replace("/*history-format*/", FormattableString.Invariant($"""SELECT {version} AS "Version" """), StringComparison.Ordinal), query.GetArguments());

    internal override string JsonRows(string alias, (string Name, string Type)[] columns) =>
        $"(SELECT {string.Join(", ", columns.Select((column, i) => $"(j.value ->> {i})::{column.Type} AS \"{column.Name}\""))} FROM json_array_elements({{0}}::json) AS j(value)) {alias}";

    internal override string JournalRanges(string rows) => SequencedJournalRanges(rows, PostgresJournalClock);
}

/// <summary>The SQLite workflow history page: one pinned WAL snapshot whose clock is the read time.</summary>
internal sealed class SqliteWorkflowHistoryStatements : WorkflowHistoryStatements
{
    internal static readonly SqliteWorkflowHistoryStatements Instance = new();

    private SqliteWorkflowHistoryStatements() { }

    internal override bool IsMissingProjection(Exception error) => false;

    internal override Task<RootWorkflowHistoryPage> ReadPageAsync(KernelDb db, string tenant, string type, string? definition,
        int? status, long? from, long? to, long? afterTime, string? afterRef, int limit, CancellationToken token) =>
        ReadSqliteRootSnapshotAsync(db, async at =>
        {
            var encodedType = DurableKeyJson.Write(type);
            var encodedDefinition = definition is null ? null : DurableKeyJson.Write(new KeyValuePair<string, string>("definition", definition));
            var earliest = from ?? long.MinValue;
            var latest = to ?? long.MaxValue;
            List<SqliteWorkflowHistoryRow> rows;
            if (afterTime is { } time && time <= latest)
            {
                // A timestamp tie is a separate seek. An OR over time and reference would revisit earlier ties on every page.
                rows = time >= earliest && afterRef is not null && limit > 0
                    ? await ReadWindowAsync(time, time, limit, afterRef)
                    : [];
                if (rows.Count < limit && time > earliest)
                    rows.AddRange(await ReadWindowAsync(earliest, time - 1, limit - rows.Count));
            }
            else
                rows = await ReadWindowAsync(earliest, latest, limit);

            var items = rows.Select(row => new RootWorkflowHistoryItem(row.Reference, row.Status,
                DurableKeyJson.Read<RootHeader>(row.Header).Labels.FirstOrDefault(label => label.Key == "definition").Value, row.UpdatedAt)).ToArray();
            return new RootWorkflowHistoryPage(items, at);

            Task<List<SqliteWorkflowHistoryRow>> ReadWindowAsync(long lower, long upper, int take, string? reference = null)
            {
                var range = reference is not null
                    ? """h."UpdatedAt" = {4} AND h."Reference" > {5}"""
                    : """h."UpdatedAt" BETWEEN {4} AND {5}""";
                var sql = """
                    /* sqlite-root-workflow-history */
                    SELECT h."Reference", l."Status", l."Header", h."UpdatedAt"
                    FROM "FoundationWorkflowHistory" h JOIN "elsa_engine_actor_list" l USING ("Tenant", "Reference")
                    WHERE h."Tenant" = {0} AND l."Type" COLLATE BINARY = {1}
                        AND ({2} IS NULL OR EXISTS (SELECT 1 FROM json_each(l."Labels") label
                            WHERE label.value COLLATE BINARY = {2}))
                        AND ({3} IS NULL OR l."Status" = {3}) AND /* chronology */
                    ORDER BY h."UpdatedAt" DESC, h."Reference" LIMIT {6}
                    """.Replace("/* chronology */", range, StringComparison.Ordinal);
                var query = FormattableStringFactory.Create(sql, tenant, encodedType, encodedDefinition, status, lower, reference ?? (object)upper, take);
                return db.Database.SqlQuery<SqliteWorkflowHistoryRow>(query).ToListAsync(token);
            }
        }, token);

    internal override string JsonRows(string alias, (string Name, string Type)[] columns) =>
        $"(SELECT {string.Join(", ", columns.Select((column, i) => $"json_extract(j.value, '$[{i}]') AS \"{column.Name}\""))} FROM json_each({{0}}) AS j) {alias}";

    internal override string JournalRanges(string rows) => SequencedJournalRanges(rows, SqliteCommitDialect.MillisecondClock);
}
