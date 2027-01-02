using System.Buffers.Binary;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>MySQL 8 (InnoDB). Its default isolation is REPEATABLE READ, so every transaction names its own.</summary>
internal sealed class MySqlDialect : EngineDialect
{
    internal static readonly MySqlDialect Instance = new();

    // Names that share a row only wait for each other longer than they have to.
    private const int NameLocks = 4096;

    internal override CommitDialect Commit { get; } = new MySqlCommitDialect();

    internal override string Sql(string sql) => Commit.Quote(sql);

    internal override async Task RequireSafeConnectionAsync(ActorDb database, CancellationToken cancellationToken)
    {
        // SQL escaping can double a 16 MiB checkpoint. Reserve another MiB for the command.
        const int minimumPacketMiB = 33;

        // A pooled session can predate a server setting change.
        const string query = "SELECT CAST(LEAST(@@SESSION.max_allowed_packet, @@GLOBAL.max_allowed_packet) AS SIGNED) AS `Value`";
        var limit = await database.Database.SqlQueryRaw<long>(query).SingleAsync(cancellationToken);
        if (limit < minimumPacketMiB * 1024 * 1024)
            throw new StoreFormatException($"MySQL max_allowed_packet is {limit} bytes. The engine requires at least {minimumPacketMiB} MiB for both the server and session. Check the server setting (64 MiB recommended) and reconnect.");
    }

    internal override Failure? Classify(Exception error) => (error as MySqlException)?.Number switch
    {
        null => null,
        1213 or 1205 => Failure.Transient, // a deadlock, a lock that took too long
        1062 or 1406 or 1048 or 1264 or 1451 or 1452 or 3819 => Failure.Definite, // a key or a constraint, a null, a value that is too long or too large
        _ => Failure.Unknown
    };

    internal override bool IgnoresCancellation => true;

    internal override string LimitLockWait(TimeSpan limit) =>
        FormattableString.Invariant($"SET SESSION innodb_lock_wait_timeout = {Math.Max(1, (long)limit.TotalSeconds)}");

    internal override string ResetLockWait => "SET SESSION innodb_lock_wait_timeout = DEFAULT";

    // MySQL has no RETURNING, so a second statement of the same command reads what the first one wrote.
    protected override string Beat(long? lease) => $"""
        INSERT INTO "elsa_engine_node" ("Id", "SeenAt", "LeaseUntil", {NodeAdvertisement.Columns})
        SELECT id, seen, leased, {NodeAdvertisement.Parameters}
        FROM (SELECT {"{0}"} AS id, clock.now AS seen, {LeaseUntil("clock.now", lease)} AS leased FROM (SELECT {Clock} AS now) clock) AS beat
        ON DUPLICATE KEY UPDATE "SeenAt" = beat.seen,{(lease is null ? "" : """ "LeaseUntil" = beat.leased,""")} {NodeAdvertisement.Update};
        SELECT "SeenAt" AS "Value" FROM "elsa_engine_node" WHERE "Id" = {"{0}"}
        """;

    internal override string ForUpdate(params string[] tables) => "FOR UPDATE OF " + string.Join(", ", tables);

    protected override string SelectHeld(string table, string where, RowHold hold) =>
        $"SELECT * FROM {table} WHERE {where} {(hold == RowHold.Shared ? "FOR SHARE" : "FOR UPDATE")}";

    protected override string SelectFree(string table, string where, string order, int count) =>
        $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count} FOR UPDATE SKIP LOCKED";

    // MySQL ends a session that idles for a lease and rolls its transaction back. Its owner is frozen or cut off, and has lost its partitions.
    // The limit stays on the session, so the engine has a connection pool of its own. The pool replaces a connection that the server has ended.
    protected override string LimitIdleTime => FormattableString.Invariant($"SET SESSION wait_timeout = {(int)Defaults.Lease.TotalSeconds}; ");

    /// <summary>
    /// The connection string with a pool for the engine alone. Connector/NET keeps a pool for each connection string, so one different value
    /// separates them. The age of a table cache matters only to CommandType.TableDirect, which the engine never uses.
    /// </summary>
    internal static string OwnPool(string connectionString) =>
        new MySqlConnectionStringBuilder(connectionString) { DefaultTableCacheAge = 86_399 }.ConnectionString;

    // The limit stays until the host has ended its transaction, which holds the engine's locks.
    internal override void Borrow(DbConnection connection) =>
        EfSessionResetInterceptor.ResetOnClose(connection, "SET SESSION wait_timeout = DEFAULT");

    internal override bool HasNodeSignals => true;

    internal override ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token) =>
        connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);

    internal override Task<StoreHead> HoldFormatAsync(ActorDb db, CancellationToken token) =>
        HoldFormatAsync(db, hint: "", ending: "FOR SHARE OF version", token);

    // MySQL's own named locks belong to the session, not to the transaction. A row that another transaction holds makes the insert wait. One
    // call takes its rows in the order of their numbers.
    internal override async Task LockKeysAsync(ActorDb db, string[] keys, CancellationToken token)
    {
        if (keys.Length == 0) return;
        var rows = keys.Select(NameLock).Distinct().Order().Select(row => FormattableString.Invariant($"({row})"));
        await db.Database.ExecuteSqlRawAsync(
            $"INSERT INTO `elsa_engine_name_lock` (`Id`) VALUES {string.Join(", ", rows)} ON DUPLICATE KEY UPDATE `Id` = `Id`", token);
    }

    private static int NameLock(string key) =>
        BinaryPrimitives.ReadUInt16LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key))) % NameLocks;

    internal override Task SaveMessagesAsync(DbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token) =>
        SaveMessagesInOrderAsync(context, messages, token);

    internal override IQueryable<StoredMessage> MessagesByDue(DbContext context) => MessagesBy(context, "Partition_Due");

    internal override IQueryable<StoredMessage> MessagesByTarget(DbContext context) => MessagesBy(context, "Partition_Target_Seq");

    // MySQL uses the index on the computed column only for a condition that names that column.
    internal override IQueryable<StoredMessage> CommandsByTarget(DbContext context) => MessagesBy(context, "Pending", "WHERE `IsCommand` = 1");

    // MySQL plans by statistics that can be minutes old. When many messages arrive after a quiet time, they still say that there are hardly any,
    // and MySQL would read all pending messages for every partition.
    private static IQueryable<StoredMessage> MessagesBy(DbContext context, string index, string condition = "") =>
        context.Set<StoredMessage>().FromSqlRaw($"SELECT * FROM `elsa_engine_message` FORCE INDEX (`IX_elsa_engine_message_{index}`) {condition}");

    internal override string AddEventHorizon =>
        """INSERT INTO `elsa_engine_event_horizon` (`Tenant`, `Through`) VALUES ({0}, 0) ON DUPLICATE KEY UPDATE `Through` = `Through`""";

    // MySQL compares a JSON string with text by its value.
    internal override Expression<Func<ActorListItemEntity, bool>> HasType(string name) => run => run.Type == name;

    // MySQL writes JSON in its own way, so the text of a label is not in the list.
    internal override Expression<Func<ActorListItemEntity, bool>> HasLabel(string label)
    {
        var labels = "[" + label + "]";
        return run => Elsa.Actors.Persistence.Schema.EntityFrameworkCore.ActorMappings.JsonContains(run.Labels, labels);
    }

    // MySQL finds the path of the label's name, $[n].Key, and the label is $[n].
    protected override string Label => """
        CAST(JSON_EXTRACT("Labels", REPLACE(JSON_UNQUOTE(JSON_SEARCH("Labels", 'one', {0}, NULL, '$[*].Key')), '.Key', '')) AS CHAR CHARACTER SET utf8mb4) COLLATE utf8mb4_bin
        """;

    // JSON_SEARCH takes a pattern.
    protected override string LabelName(string label) =>
        label.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);

    protected override string Document(string parameter) => $"CAST({parameter} AS JSON)";

    internal override string WorkerAssignmentIndexes => """
        SELECT INDEX_NAME AS `Name`, MAX(NON_UNIQUE) = 0 AS `Unique`,
            GROUP_CONCAT(COALESCE(COLUMN_NAME, EXPRESSION), IF(SUB_PART IS NULL, '', CONCAT('(', SUB_PART, ')')),
                IF(COLLATION = 'D', ' DESC', '') ORDER BY SEQ_IN_INDEX SEPARATOR ', ') AS `Columns`
        FROM information_schema.STATISTICS
        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'elsa_engine_worker_assignment' AND IS_VISIBLE = 'YES'
        GROUP BY INDEX_NAME
        """;

}
