using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Text.RegularExpressions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using ActorListItemEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.ActorListItemEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed class PostgreSqlDialect : EngineDialect
{
    internal static readonly PostgreSqlDialect Instance = new();

    private readonly SharedOptions<EnginePostgreSqlDbContext> _options = new(options => options.UseNpgsql());

    internal override string ForUpdate(params string[] tables) => "FOR UPDATE OF " + string.Join(", ", tables);

    // jsonb refuses the character that \u0000 stands for, so the list keeps the escape itself as text.
    internal override string ToDocument(string json) => EscapedCharacter.Replace(json, match => match.Value switch
    {
        """\u0000""" => """\\u0000""",
        """\\""" => """\\\\""",
        _ => match.Value
    });

    private static readonly Regex EscapedCharacter = new("""\\(?:u0000|.)""", RegexOptions.CultureInvariant);

    internal override Expression<Func<ActorListItemEntity, bool>> HasLabel(string label)
    {
        var labels = "[" + ToDocument(label) + "]";
        return run => EF.Functions.JsonContains(run.Labels, labels);
    }

    internal override ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token) =>
        connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);

    // A query that takes keys as an array and seeks each has one good plan, whatever the array holds. But a short array always seems cheaper to
    // PostgreSQL than the plan it could keep, so it plans the query again on every call. A kept plan can't use a partial index whose condition
    // names a value that the query passes as a parameter. So only the transactions that need it ask for it.
    protected override string KeepPlans => "SET LOCAL plan_cache_mode = force_generic_plan; ";

    // A snapshot locks no rows, but while it is open PostgreSQL can't clean up a row that was deleted or changed after it, in any table.
    protected override string LimitIdleTime => FormattableString.Invariant(
        $"SET LOCAL idle_in_transaction_session_timeout = {PostgresFormatHold.LongestIdleMilliseconds}; ");

    internal override CommitDialect Commit { get; } = new PostgreSqlCommitDialect();

    internal override Failure? Classify(Exception error) => error is not PostgresException { SqlState: var state } ? null : state switch
    {
        PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.LockNotAvailable => Failure.Transient,
        _ when state.StartsWith("22", StringComparison.Ordinal) || state.StartsWith("23", StringComparison.Ordinal) => Failure.Definite,
        _ => Failure.Unknown
    };

    internal override string LimitLockWait(TimeSpan limit) => FormattableString.Invariant($"SET LOCAL lock_timeout = {Milliseconds(limit)}");

    internal override string LimitStatementTime(TimeSpan limit) => FormattableString.Invariant($"SET LOCAL statement_timeout = {Milliseconds(limit)}");

    // A limit of 0 would be none.
    private static long Milliseconds(TimeSpan limit) => Math.Max(1, (long)limit.TotalMilliseconds);

    // An UPDATE over a list of ids could lock its rows in the order in which the table has them.
    internal override string UpdatePartitions(string ids, string set, string where) => $"""
        WITH held AS (SELECT "Id" FROM "elsa_engine_partition" WHERE "Id" IN ({ids}) ORDER BY "Id" FOR UPDATE)
        UPDATE "elsa_engine_partition" SET {set} FROM held WHERE "elsa_engine_partition"."Id" = held."Id" AND ({where})
        """;

    protected override string SelectHeld(string table, string where, RowHold hold) =>
        $"SELECT * FROM {table} WHERE {where} {(hold == RowHold.Shared ? "FOR SHARE" : "FOR UPDATE")}";

    protected override string SelectFree(string table, string where, string order, int count) =>
        $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count} FOR UPDATE SKIP LOCKED";

    internal override Task<StoreHead> HoldFormatAsync(EngineDb db, CancellationToken token) => PostgresFormatHold.HoldAsync(db, token);

    // Marks are written all the time, so this read shares the round trip that holds the format.
    internal override Task<IReadOnlyList<EfStore.WorkerRoot>> HoldFormatAndFindAsync(EngineDb db, string[] actors, string[] references,
        CancellationToken token) => PostgresFormatHold.HoldAndFindAsync(db, actors, references, token);

    // Every transaction takes its locks in the order of their numbers, also when two names share one.
    internal override Task LockKeysAsync(EngineDb db, string[] keys, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(ordered.lock_id)
            FROM (SELECT DISTINCT pg_catalog.hashtextextended(key COLLATE "C", 625728219) AS lock_id
                FROM unnest({keys}::text[]) AS waits(key)) ordered
            ORDER BY ordered.lock_id
            """, token);

    internal override async Task NumberAsync(EngineDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        // The order between workflows does not matter.
        if (messages.DistinctBy(message => message.Target).Count() == messages.Count) return;
        var places = await context.Database.SqlQuery<long>($"""
            SELECT nextval(pg_get_serial_sequence('elsa_engine_message', 'Seq')) AS "Value" FROM generate_series(1, {messages.Count})
            """).ToListAsync(token);
        places.Sort();
        foreach (var (message, place) in messages.Zip(places)) message.Seq = place;
    }

    internal override string DeleteJobReceipts => """
        WITH candidates AS MATERIALIZED (SELECT locator AS ctid FROM (SELECT ctid AS locator FROM "elsa_engine_worker_assignment"
        WHERE "Tenant"={0} AND "ReceiptUntil"<={1}
        ORDER BY "ReceiptUntil" LIMIT 64) bounded LIMIT {2}),
        due AS MATERIALIZED (SELECT t.ctid FROM candidates c JOIN "elsa_engine_worker_assignment" t ON t.ctid=c.ctid
            FOR UPDATE OF t SKIP LOCKED)
        DELETE FROM "elsa_engine_worker_assignment" a USING due
        WHERE a.ctid=due.ctid AND a."Tenant"={0} AND a."ReceiptUntil"<={1}
        """;

    // PostgreSQL shows the order, collation and operator class of a column where they differ from the column's defaults. The columns themselves
    // must sort by "C", as the store's queries do. Storage options do not matter here.
    internal override string WorkerAssignmentIndexes => """
        SELECT c.relname::text AS "Name", i.indisunique AS "Unique",
            regexp_replace(pg_catalog.pg_get_indexdef(i.indexrelid, 0, true), '^.* USING "?btree"? | WITH \([^)]*\)', '', 'g') AS "Columns"
        FROM pg_catalog.pg_index i JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid
        WHERE i.indrelid = '"elsa_engine_worker_assignment"'::regclass AND i.indisvalid AND i.indisready AND i.indislive
            AND NOT EXISTS (SELECT 1 FROM unnest(i.indcollation) key(id) WHERE key.id NOT IN (0, 'pg_catalog."C"'::regcollation))
        """;

    protected override EngineDbContext Create(DbContextOptions<EngineDb> host) => new EnginePostgreSqlDbContext(_options.For(host));
}
