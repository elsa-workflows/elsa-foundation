using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The workflow history statements for one engine (#6350 step 3): the history page read, the row sources and classifier of
/// the history writer, and the history audit's snapshot and fragments. The page read reads the page and the clock in one
/// snapshot and owns its engine's profile, format, version and source checks.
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

    /// <summary>A journal row's Playback facts by this engine's JSON rules (<see cref="EfStore.ClassifyPlayback"/>).</summary>
    internal abstract (List<PlaybackCandidate> Candidates, PlaybackInvalidSlot? Invalid) ClassifyPlayback(int partition, long position,
        string entries);

    /// <summary>Begins the audit's own read transaction on the open connection.</summary>
    internal abstract Task<DbTransaction> BeginAuditAsync(KernelDb db, CancellationToken token);

    /// <summary>Declares the audit's own transaction read-only, on engines that declare it.</summary>
    internal abstract Task SetAuditReadOnlyAsync(KernelDb db, DbTransaction own, CancellationToken token);

    /// <summary>The audited row's Playback observations, as the projection trigger read them on this engine.</summary>
    internal abstract string AuditObservations { get; }

    /// <summary>The audited row's scope memberships, as the projection trigger derived them on this engine.</summary>
    internal abstract string AuditScopeRows { get; }

    /// <summary>The raw journal row's entry count in the audit's range check: a JSON array's length, at least one; one otherwise.</summary>
    internal abstract string AuditEntryCount { get; }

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
        if (!db.SupportsRootWorkflowHistory)
            throw new StoreFormatException("This store profile does not carry workflow history.");
        var expected = db.RequiredFormat;
        var projectionVersion = WorkflowHistoryVersion(db);
        var projection = ActorListProjection.Of(db);
        var triggers = projection.WorkflowHistoryTriggers;
        // On a qualified list the reader binds the list, the marker and the history format to the history table's schema,
        // as the list reader binds its own dependencies, so a relation earlier on the search path is refused. In every mode
        // the filters are encoded here with the projector's transform, so the read resolves no function through the search path.
        var bound = projection.Qualified;
        var encodedType = EncodeListFilter(DurableKeyJson.Write(type));
        var encodedDefinition = definition is null ? null : EncodeListFilter(DurableKeyJson.Write(new KeyValuePair<string, string>("definition", definition)));
        var rows = await db.Database.SqlQuery<RootWorkflowHistoryRow>(StoreDefinitionsRevision.AddPostgresStamp(WithHistoryFormat(db, projectionVersion, $"""
            WITH kernel AS (
                SELECT "StoreSchema", "MessageProtocol", "JournalCodec" FROM "KernelStoreVersions" WHERE "Id" = {StoreVersionEntity.MarkerId}
            ), format AS (
                /*history-format*/
            ), readiness AS (
                -- A renamed source can still serve its projection until a canonical source replaces it.
                SELECT EXISTS (
                    SELECT 1 FROM pg_catalog.pg_class relation
                    WHERE relation.relkind = 'r' AND relation.relnamespace = (SELECT relnamespace FROM pg_catalog.pg_class
                            WHERE oid = to_regclass('"FoundationWorkflowHistory"'))
                        AND (CASE WHEN to_regclass('"Instances"') IS NOT NULL THEN relation.oid = to_regclass('"Instances"')
                            ELSE {triggers.Length} = 0 OR relation.relhastriggers END)
                        AND {triggers.Length} = (
                            SELECT count(*) FROM pg_catalog.pg_trigger source
                            JOIN pg_catalog.pg_proc installed ON installed.oid = source.tgfoid
                                AND installed.pronamespace = relation.relnamespace AND installed.proname = source.tgname
                            WHERE source.tgrelid = relation.oid
                                AND source.tgname::text = ANY({triggers}) AND source.tgenabled IN ('O', 'A'))
                        AND (NOT {bound} OR {(db.UsesMigrations ? 2 : 3)} = (
                            SELECT count(*) FROM pg_catalog.pg_class dependency
                            WHERE dependency.relnamespace = relation.relnamespace AND dependency.oid IN (
                                to_regclass('"FoundationActorList"'), to_regclass('"KernelStoreVersions"'),
                                to_regclass('"FoundationWorkflowHistoryFormat"'))))
                ) AS "TriggerEnabled"
            ), page AS (
                SELECT l."Reference", l."Status", l."Header", h."UpdatedAt"
                FROM "FoundationWorkflowHistory" h JOIN "FoundationActorList" l USING ("Tenant", "Reference")
                WHERE h."Tenant" = {tenant} AND (SELECT "TriggerEnabled" FROM readiness)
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
            SELECT page.*, kernel.*, /*definitions-stamp*/ AS "DefinitionStamp", (SELECT "Version" FROM format) AS "Version",
                (SELECT "TriggerEnabled" FROM readiness) AS "TriggerEnabled",
                floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
            FROM (VALUES (1)) stamp(id) LEFT JOIN page ON true LEFT JOIN kernel ON true
            ORDER BY page."UpdatedAt" DESC, page."Reference" COLLATE "C"
            """))).ToListAsync(token);
        var first = rows[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec, first.DefinitionStamp);
        RequireHistoryVersion(first.Version, projectionVersion);
        if (!first.TriggerEnabled) throw new StoreFormatException("The workflow history source or one of its projection triggers is missing or disabled.");
        var items = rows.Where(row => row.Reference is not null).Select(row =>
        {
            var definition = DurableKeyJson.Read<RootHeader>(row.Header!).Labels.FirstOrDefault(label => label.Key == "definition").Value;
            return new RootWorkflowHistoryItem(row.Reference!, (InstanceStatus)row.Status!.Value, definition, row.UpdatedAt!.Value);
        }).ToArray();
        return new(items, first.AsOf);
    }

    // The store marker covers the history of a store that the migrations create. The other formats keep a version of its own.
    private static FormattableString WithHistoryFormat(KernelDb db, int version, FormattableString query) =>
        System.Runtime.CompilerServices.FormattableStringFactory.Create(query.Format.Replace("/*history-format*/", db.UsesMigrations
            ? FormattableString.Invariant($"""SELECT {version} AS "Version" """)
            : """SELECT "Version" FROM "FoundationWorkflowHistoryFormat" WHERE "Singleton" """, StringComparison.Ordinal), query.GetArguments());

    internal override string JsonRows(string alias, (string Name, string Type)[] columns) =>
        $"(SELECT {string.Join(", ", columns.Select((column, i) => $"(j.value ->> {i})::{column.Type} AS \"{column.Name}\""))} FROM json_array_elements({{0}}::json) AS j(value)) {alias}";

    internal override string JournalRanges(string rows) => SequencedJournalRanges(rows, PostgresJournalClock);

    internal override (List<PlaybackCandidate> Candidates, PlaybackInvalidSlot? Invalid) ClassifyPlayback(int partition, long position,
        string entries) => EfStore.ClassifyPlayback(partition, position, entries, sqlite: false);

    internal override async Task<DbTransaction> BeginAuditAsync(KernelDb db, CancellationToken token) =>
        await db.Database.GetDbConnection().BeginTransactionAsync(IsolationLevel.RepeatableRead, token);

    internal override async Task SetAuditReadOnlyAsync(KernelDb db, DbTransaction own, CancellationToken token)
    {
        await using var readOnly = Command(db.Database.GetDbConnection(), own, "SET TRANSACTION READ ONLY");
        await readOnly.ExecuteNonQueryAsync(token);
    }

    // Keep the JSON number lexemes on PostgreSQL. jsonb would normalize exponent notation before
    // validating At, making records playable that Native's integral JSON decoder refuses.
    internal override string AuditObservations { get; } = PlaybackObservations($"""
        SELECT slot - 1 AS "Slot", cell
        FROM "Journal" j CROSS JOIN LATERAL json_array_elements(
            CASE WHEN json_typeof(j."Entries"::json) = 'array'
                THEN j."Entries"::json ELSE json_build_array(j."Entries"::json) END
        ) WITH ORDINALITY item(cell, slot)
        WHERE {PlaybackRawRow}
        """, key => $"json_typeof(cell->'{key}')", key => $"(cell->>'{key}') COLLATE \"C\"", "number", "string", $"""
        (CASE WHEN json_typeof(cell->'At') = 'number' AND length(cell->>'At') <= 16
            AND cell->>'At' ~ '^-?(0|[1-9][0-9]*)$' THEN (cell->>'At')::bigint {TimestampRange} ELSE false END)
        """, "json_each(CASE WHEN json_typeof(cell) = 'object' THEN cell ELSE json_build_object() END)", """
        json_build_object('NativeStructure', 1, 'Kind', cell->'Kind', 'At', cell->'At',
            'Frame', cell->'Frame', 'Node', cell->'Node', 'Parent', cell->'Parent')::text
        """, sqlite: false);

    internal override string AuditScopeRows => PostgresPlaybackScopeRows;

    internal override string AuditEntryCount =>
        """GREATEST(CASE WHEN json_typeof(j."Entries"::json) = 'array' THEN json_array_length(j."Entries"::json) ELSE 1 END, 1)""";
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
                    FROM "FoundationWorkflowHistory" h JOIN "FoundationActorList" l USING ("Tenant", "Reference")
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

    internal override (List<PlaybackCandidate> Candidates, PlaybackInvalidSlot? Invalid) ClassifyPlayback(int partition, long position,
        string entries) => EfStore.ClassifyPlayback(partition, position, entries, sqlite: true);

    // A SQLite transaction reads one snapshot.
    internal override Task<DbTransaction> BeginAuditAsync(KernelDb db, CancellationToken token) =>
        Task.FromResult<DbTransaction>(((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true));

    internal override Task SetAuditReadOnlyAsync(KernelDb db, DbTransaction own, CancellationToken token) => Task.CompletedTask;

    internal override string AuditObservations { get; } = PlaybackObservations($"""
        SELECT CAST(item.key AS INTEGER) AS "Slot", CASE WHEN item.type = 'object' THEN item.value ELSE json_object() END AS cell
        FROM "Journal" j, json_each(CASE WHEN json_type(j."Entries") = 'array' THEN j."Entries"
            ELSE json_array(json(j."Entries")) END) item
        WHERE {PlaybackRawRow}
        """, key => $"json_type(cell, '$.{key}')", key => $"CAST(json_extract(cell, '$.{key}') AS TEXT) COLLATE BINARY",
        "integer", "text", $"(typeof(json_extract(cell, '$.At')) = 'integer' AND json_extract(cell, '$.At') {TimestampRange})",
        "json_each(cell)", """
        json_object('NativeStructure', 1, 'Kind', json_extract(cell, '$.Kind'), 'At', json_extract(cell, '$.At'),
            'Frame', json_extract(cell, '$.Frame'), 'Node', json_extract(cell, '$.Node'), 'Parent', json_extract(cell, '$.Parent'))
        """, sqlite: true);

    internal override string AuditScopeRows => SqlitePlaybackScopeRows;

    internal override string AuditEntryCount =>
        """max(CASE WHEN json_type(j."Entries") = 'array' THEN json_array_length(j."Entries") ELSE 1 END, 1)""";
}
