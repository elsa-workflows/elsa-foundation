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
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>MySQL 8 (InnoDB). Its default isolation is REPEATABLE READ, so every transaction names its own.</summary>
internal sealed class MySqlDialect : EngineDialect
{
    internal static readonly MySqlDialect Instance = new();

    // Names that share a row only wait for each other longer than they have to.
    private const int NameLocks = 4096;

    private readonly SharedOptions<EngineMySqlDbContext> _options = new(options => options.UseMySQL());

    internal override Engine Engine { get; } = new MySqlEngine { Isolation = IsolationLevel.ReadCommitted };

    internal override string Sql(string sql) => Engine.Sql(sql);

    internal override string ForUpdate(params string[] tables) => "FOR UPDATE OF " + string.Join(", ", tables);

    protected override string SelectHeld(string table, string where, RowHold hold) =>
        $"SELECT * FROM {table} WHERE {where} {(hold == RowHold.Shared ? "FOR SHARE" : "FOR UPDATE")}";

    protected override string SelectFree(string table, string where, string order, int count) =>
        $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count} FOR UPDATE SKIP LOCKED";

    // The limit stays on the session, so the engine has a connection pool of its own (MySqlSessionLimits). The pool replaces a connection that
    // the server has ended.
    protected override string LimitIdleTime => $"SET {MySqlSessionAbort.IdleLimit(Defaults.Lease)}; ";

    // The limit stays until the host has ended its transaction, which holds the engine's locks.
    internal override void Borrow(DbConnection connection) =>
        EfSessionResetInterceptor.ResetOnClose(connection, "SET SESSION wait_timeout = DEFAULT");

    protected override string Clock => Engine.Now;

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

    protected override EngineDbContext Create(DbContextOptions<EngineDb> host) => new EngineMySqlDbContext(_options.For(host));
}
