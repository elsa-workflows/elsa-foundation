using System.Buffers.Binary;
using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>MySQL 8 (InnoDB). Its default isolation is REPEATABLE READ, so every transaction names its own.</summary>
internal sealed class MySqlDialect : EngineDialect
{
    internal static readonly MySqlDialect Instance = new();

    // Names that share a row only wait for each other longer than they have to.
    private const int NameLocks = 4096;

    private readonly SharedOptions<EngineMySqlDbContext> _options = new(options => options.UseMySQL());

    internal override CommitDialect Commit { get; } = new MySqlCommitDialect();

    internal override string Sql(string sql) => Commit.Quote(sql);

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

    // The node has every partition that the update found, and no other of these.
    internal override string TakePartitions(string ids, string set, string where) => $"""
        {UpdatePartitions(ids, set, where)};
        SELECT "Id", "Epoch", "Position", {Clock} AS "Now", "Died" FROM "elsa_engine_partition"
        WHERE ROW_COUNT() > 0 AND "Id" IN ({ids}) AND "Owner" = {"{0}"}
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

    internal override Task<StoreHead> HoldFormatAsync(EngineDb db, CancellationToken token) =>
        HoldFormatAsync(db, hint: "", ending: "FOR SHARE OF version", token);

    // MySQL's own named locks belong to the session, not to the transaction. A row that another transaction holds makes the insert wait. One
    // call takes its rows in the order of their numbers.
    internal override async Task LockKeysAsync(EngineDb db, string[] keys, CancellationToken token)
    {
        if (keys.Length == 0) return;
        var rows = keys.Select(NameLock).Distinct().Order().Select(row => FormattableString.Invariant($"({row})"));
        await db.Database.ExecuteSqlRawAsync(
            $"INSERT INTO `elsa_engine_name_lock` (`Id`) VALUES {string.Join(", ", rows)} ON DUPLICATE KEY UPDATE `Id` = `Id`", token);
    }

    private static int NameLock(string key) =>
        BinaryPrimitives.ReadUInt16LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key))) % NameLocks;

    internal override Task SaveMessagesAsync(EngineDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token) =>
        SaveMessagesInOrderAsync(context, messages, token);

    internal override IQueryable<StoredMessage> MessagesByDue(EngineDbContext context) => MessagesBy(context, "Partition_Due");

    internal override IQueryable<StoredMessage> MessagesByTarget(EngineDbContext context) => MessagesBy(context, "Partition_Target_Seq");

    // MySQL plans by statistics that can be minutes old. When many messages arrive after a quiet time, they still say that there are hardly any,
    // and MySQL would read all pending messages for every partition.
    private static IQueryable<StoredMessage> MessagesBy(EngineDbContext context, string index) =>
        context.Set<StoredMessage>().FromSqlRaw($"SELECT * FROM `elsa_engine_message` FORCE INDEX (`IX_elsa_engine_message_{index}`)");

    internal override string AddEventHorizon =>
        """INSERT INTO `elsa_engine_event_horizon` (`Tenant`, `Through`) VALUES ({0}, 0) ON DUPLICATE KEY UPDATE `Through` = `Through`""";

    internal override string DeleteJobReceipts => """
        DELETE job FROM `elsa_engine_worker_assignment` AS job JOIN (
            SELECT `Tenant`, `Partition`, `Actor`, `Creation`, `Generation` FROM `elsa_engine_worker_assignment`
            WHERE `Tenant` = {0} AND `ReceiptUntil` <= {1} ORDER BY `ReceiptUntil` LIMIT {2} FOR UPDATE SKIP LOCKED) AS due
        USING (`Tenant`, `Partition`, `Actor`, `Creation`, `Generation`)
        """;

    // MySQL compares a JSON string with text by its value.
    internal override Expression<Func<ActorListItemEntity, bool>> HasType(string name) => run => run.Type == name;

    // MySQL writes JSON in its own way, so the text of a label is not in the list.
    internal override Expression<Func<ActorListItemEntity, bool>> HasLabel(string label)
    {
        var labels = "[" + label + "]";
        return run => EngineMySqlDbContext.JsonContains(run.Labels, labels);
    }

    internal override string WorkerAssignmentIndexes => """
        SELECT INDEX_NAME AS `Name`, MAX(NON_UNIQUE) = 0 AS `Unique`,
            GROUP_CONCAT(COALESCE(COLUMN_NAME, EXPRESSION), IF(SUB_PART IS NULL, '', CONCAT('(', SUB_PART, ')')),
                IF(COLLATION = 'D', ' DESC', '') ORDER BY SEQ_IN_INDEX SEPARATOR ', ') AS `Columns`
        FROM information_schema.STATISTICS
        WHERE TABLE_SCHEMA = DATABASE() AND TABLE_NAME = 'elsa_engine_worker_assignment' AND IS_VISIBLE = 'YES'
        GROUP BY INDEX_NAME
        """;

    protected override EngineDbContext Create(DbContextOptions<EngineDb> host) => new EngineMySqlDbContext(_options.For(host));
}
