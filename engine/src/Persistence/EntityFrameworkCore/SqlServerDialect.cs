using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// SQL Server holds rows by a hint on the table. The database must have READ_COMMITTED_SNAPSHOT and ALLOW_SNAPSHOT_ISOLATION on, so that
/// readers don't wait for writers.
/// </summary>
internal sealed class SqlServerDialect : EngineDialect
{
    // The statement that takes the locks raises it when it can't have one. sp_getapplock itself only returns a code.
    private const int LockRefused = 51205;

    internal static readonly SqlServerDialect Instance = new();

    private readonly SharedOptions<EngineSqlServerDbContext> _options = new(options => options.UseSqlServer());

    internal override CommitDialect Commit { get; } = new SqlServerCommitDialect();

    internal override Failure? Classify(Exception error) => (error as SqlException)?.Number switch
    {
        null => null,
        1205 or 1222 => Failure.Transient, // a deadlock, a lock that took too long
        2627 or 2601 or 547 or 515 or 8152 or 2628 => Failure.Definite, // a key or a constraint, a null, a value that is too long
        _ => Failure.Unknown
    };

    // The pool resets the limit when it hands the connection out again.
    internal override string LimitLockWait(TimeSpan limit) => FormattableString.Invariant($"SET LOCK_TIMEOUT {Math.Max(1, (long)limit.TotalMilliseconds)}");

    // SQL Server has no ON CONFLICT. The hint keeps a second first beat of the node from inserting it as well.
    protected override string Beat(long? lease) => $"""
        MERGE "elsa_engine_node" WITH (HOLDLOCK) AS node
        USING (SELECT {"{0}"} AS "Id", clock.now AS "SeenAt", {LeaseUntil("clock.now", lease)} AS "LeaseUntil" FROM (SELECT {Clock} AS now) clock) AS beat
        ON node."Id" = beat."Id"
        WHEN MATCHED THEN UPDATE SET "SeenAt" = beat."SeenAt",{(lease is null ? "" : """ "LeaseUntil" = beat."LeaseUntil",""")} {NodeAdvertisement.Update}
        WHEN NOT MATCHED THEN INSERT ("Id", "SeenAt", "LeaseUntil", {NodeAdvertisement.Columns})
            VALUES (beat."Id", beat."SeenAt", beat."LeaseUntil", {NodeAdvertisement.Parameters})
        OUTPUT inserted."SeenAt" AS "Value";
        """;

    internal override string TakePartitions(string ids, string set, string where) => $"""
        UPDATE "elsa_engine_partition" SET {set}
        OUTPUT inserted."Id", inserted."Epoch", inserted."Position", {Clock} AS "Now", inserted."Died"
        WHERE "Id" IN ({ids}) AND ({where})
        """;

    internal override string HadOtherOwner => $"CASE WHEN {base.HadOtherOwner} THEN 1 ELSE 0 END";

    // An update lock would let others share the row, and the holder would not see what they add to the workflow.
    internal override string HoldHint => "WITH (XLOCK, ROWLOCK)";

    private const string SharedHoldHint = "WITH (REPEATABLEREAD, ROWLOCK)";

    // The rows are locked in the order in which the plan reads the tables, and this keeps it the order of the query.
    internal override string ForUpdate(params string[] tables) => "OPTION (FORCE ORDER)";

    protected override string SelectHeld(string table, string where, RowHold hold) =>
        $"SELECT * FROM {table} {(hold == RowHold.Shared ? SharedHoldHint : HoldHint)} WHERE {where}";

    protected override string SelectFree(string table, string where, string order, int count) =>
        $"SELECT TOP ({count}) * FROM {table} WITH (XLOCK, ROWLOCK, READPAST) WHERE {where} ORDER BY \"{order}\"";

    internal override bool HasNodeSignals => true;

    internal override ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token) =>
        connection.BeginTransactionAsync(IsolationLevel.Snapshot, token);

    // A connection keeps the isolation of its last transaction, also after it went back to the pool. The next statement that runs without a
    // transaction would fail when another writer changed the same row.
    internal override async ValueTask EndSnapshotAsync(DbConnection connection, DbTransaction snapshot)
    {
        await using (snapshot)
        {
            if (connection.State != ConnectionState.Open) return;
            await using var end = connection.CreateCommand();
            // The server ends the transaction itself after some errors. It then has no connection anymore.
            end.Transaction = snapshot.Connection is null ? null : snapshot;
            end.CommandText = "IF @@TRANCOUNT > 0 COMMIT; SET TRANSACTION ISOLATION LEVEL READ COMMITTED";
            try { await end.ExecuteNonQueryAsync(); }
            catch (DbException) { } // Usually a lost connection. The snapshot has its answers, so this doesn't replace them.
        }
    }

    internal override Task<StoreHead> HoldFormatAsync(EngineDb db, CancellationToken token) => HoldFormatAsync(db, SharedHoldHint, ending: "", token);

    internal override async Task LockKeysAsync(EngineDb db, string[] keys, CancellationToken token)
    {
        if (keys.Length == 0) return;
        var locks = keys.Select(LockName).Distinct().Order(StringComparer.Ordinal).ToArray();
        await db.Database.ExecuteSqlRawAsync($"""
            DECLARE @lock int = 0;
            {string.Join("\n", locks.Select((_, at) => $"IF @lock >= 0 EXEC @lock = sp_getapplock @Resource = {{{at}}}, @LockMode = 'Exclusive', @LockOwner = 'Transaction';"))}
            IF @lock < 0 THROW {LockRefused}, 'The store could not lock a key.', 1;
            """, locks, token);
    }

    // A key can be longer than the name of a lock.
    private static string LockName(string key) => "elsa_engine:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    internal override Task SaveMessagesAsync(EngineDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token) =>
        SaveMessagesInOrderAsync(context, messages, token);

    internal override bool IsConflict(Exception error) => base.IsConflict(error) || error.GetBaseException() is SqlException { Number: LockRefused };

    internal override string AddEventHorizon => """
        INSERT INTO "elsa_engine_event_horizon" ("Tenant", "Through") SELECT {0}, 0
        WHERE NOT EXISTS (SELECT 1 FROM "elsa_engine_event_horizon" WITH (UPDLOCK, HOLDLOCK) WHERE "Tenant" = {0})
        """;

    internal override string DeleteJobReceipts => """
        DELETE TOP ({2}) FROM "elsa_engine_worker_assignment" WITH (ROWLOCK, READPAST) WHERE "Tenant" = {0} AND "ReceiptUntil" <= {1}
        """;

    internal override string WorkerAssignmentIndexes => """
        SELECT i.name AS "Name", i.is_unique AS "Unique", CONCAT(
            (SELECT STRING_AGG(CONCAT(c.name, IIF(k.is_descending_key = 1, ' DESC', '')), ', ') WITHIN GROUP (ORDER BY k.key_ordinal)
                FROM sys.index_columns k JOIN sys.columns c ON c.object_id = k.object_id AND c.column_id = k.column_id
                WHERE k.object_id = i.object_id AND k.index_id = i.index_id AND k.is_included_column = 0),
            ' WHERE ' + i.filter_definition) AS "Columns"
        FROM sys.indexes i WHERE i.object_id = OBJECT_ID('elsa_engine_worker_assignment') AND i.is_disabled = 0 AND i.name IS NOT NULL
        """;

    protected override EngineDbContext Create(DbContextOptions<EngineDb> host) => new EngineSqlServerDbContext(_options.For(host));
}
