using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using JournalEntryEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.JournalEntryEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>SQLite has one writer at a time, so that every row a transaction reads is held.</summary>
internal sealed partial class SqliteDialect : EngineDialect
{
    internal static readonly SqliteDialect Instance = new();

    private readonly SharedOptions<EngineSqliteDbContext> _options = new(options => options.UseSqlite());

    internal override string ForUpdate(params string[] tables) => "";

    internal override async Task NumberAsync(EngineDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        if (messages.Count == 0) return;
        var stored = await context.Set<StoredMessage>().MaxAsync(row => (long?)row.Seq, token) ?? 0;
        var added = context.ChangeTracker.Entries<StoredMessage>().Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity.Seq);
        var last = added.Append(stored).Max();
        foreach (var message in messages) message.Seq = ++last;
    }

    // SQLite would read the whole table for the query of the other databases. This one uses the index on both columns.
    internal override IQueryable<T> OfWorkflows<T>(EngineDbContext context, string[] ids)
    {
        var partitions = ids.Select(id => new InstanceRef(id).Partition).Distinct().ToArray();
        return context.Set<T>().Where(row => partitions.Contains(EF.Property<int>(row, nameof(JournalEntryEntity.Partition))) &&
            ids.Contains(EF.Property<string>(row, nameof(JournalEntryEntity.Actor))));
    }

    internal override bool CanLimitPerRow => false;

    internal override CommitDialect Commit { get; } = new SqliteCommitDialect();

    internal override Failure? Classify(Exception error) => (error as SqliteException)?.SqliteErrorCode switch
    {
        null => null,
        5 or 6 => Failure.Transient, // SQLITE_BUSY and SQLITE_LOCKED
        19 => Failure.Definite, // SQLITE_CONSTRAINT
        _ => Failure.Unknown
    };

    // SQLite allows at most 1,000 conditions in a chain of ORs, and a store can have more partitions.
    internal override string IsOneOf(string first, string second, IEnumerable<(int First, long Second)> pairs) =>
        $"({first}, {second}) IN (VALUES {string.Join(", ", pairs.Select(pair => FormattableString.Invariant($"({pair.First}, {pair.Second})")))})";

    protected override string SelectHeld(string table, string where, RowHold hold) => $"SELECT * FROM {table} WHERE {where}";

    protected override string SelectFree(string table, string where, string order, int count) =>
        $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count}";

    // EF cannot begin a deferred transaction, the only one that does not take the place of the writer.
    internal override ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token) =>
        new(((SqliteConnection)connection).BeginTransaction(deferred: true));

    internal override async Task<long> ReadSnapshotTimeAsync(EngineDb db, bool keepPlans, CancellationToken token) =>
        (await ReadHeadAsync(db, token)).Now;

    internal override async Task<IDbContextTransaction> BeginAsync(EngineDb db, bool readOnly, CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        token.ThrowIfCancellationRequested();
        if (!readOnly) return await base.BeginAsync(db, readOnly, token);
        // The connection ends this transaction when it closes.
        return (await db.Database.UseTransactionAsync(await BeginSnapshotAsync(db.Database.GetDbConnection(), token), token))!;
    }

    // No other connection can change the format while this one writes.
    internal override Task<StoreHead> HoldFormatAsync(EngineDb db, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return ReadHeadAsync(db, token);
    }

    internal override Task LockKeysAsync(EngineDb db, string[] keys, CancellationToken token) => Task.CompletedTask;

    // The expiry index selects the page, and rowid seeks delete its rows.
    internal override string DeleteJobReceipts => """
        DELETE FROM "elsa_engine_worker_assignment" NOT INDEXED WHERE "Tenant"={0} AND "ReceiptUntil"<={1}
        AND rowid IN (SELECT rowid FROM "elsa_engine_worker_assignment"
        WHERE "Tenant"={0} AND "ReceiptUntil"<={1} ORDER BY "ReceiptUntil" LIMIT {2})
        """;

    internal override string WorkerAssignmentIndexes => """
        SELECT name AS "Name", sql LIKE 'CREATE UNIQUE %' AS "Unique", substr(sql, instr(sql, '" (') + 2) AS "Columns"
        FROM main.sqlite_schema WHERE type = 'index' AND tbl_name = 'elsa_engine_worker_assignment' AND sql IS NOT NULL
        """;

    protected override EngineDbContext Create(DbContextOptions<EngineDb> host) => new EngineSqliteDbContext(_options.For(host));
}
