using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using ActorListItemEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.ActorListItemEntity;
using JournalEntryEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.JournalEntryEntity;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// What each database writes in its own way for the parts of the store that query the engine's EF model. Everything else is one query
/// for every database.
/// </summary>
internal abstract class EngineDialect
{
    internal static EngineDialect For(EngineDb db) =>
        db.Database.IsNpgsql() ? PostgreSqlDialect.Instance
        : db.Database.IsSqlite() ? SqliteDialect.Instance
        : db.Database.IsSqlServer() ? SqlServerDialect.Instance
        : db.Database.ProviderName == EfProviderNames.MySql ? MySqlDialect.Instance
        : throw new NotSupportedException("The engine's store has no dialect for this database.");

    /// <summary>The database in the older statements of the store, on a database that has statements of its own there.</summary>
    internal virtual Engine? Engine => null;

    /// <summary>The store writes its SQL with "double quotes" around names. This is <paramref name="sql"/> as the database reads it.</summary>
    internal virtual string Sql(string sql) => sql;

    /// <summary>Follows a table in a query that holds its rows of that table until the transaction ends, together with <see cref="ForUpdate"/>.</summary>
    internal virtual string HoldHint => "";

    /// <summary>Ends a query that holds its rows of <paramref name="tables"/>, in that order, until the transaction ends.</summary>
    internal abstract string ForUpdate(params string[] tables);

    /// <summary>The query for the rows of <paramref name="table"/> that <paramref name="where"/> finds, held until the transaction ends.</summary>
    protected abstract string SelectHeld(string table, string where, RowHold hold);

    /// <summary>The first <paramref name="count"/> of those rows by <paramref name="order"/> that no other transaction holds.</summary>
    protected abstract string SelectFree(string table, string where, string order, int count);

    /// <summary>Who else can hold the rows that a query holds.</summary>
    protected enum RowHold
    {
        /// <summary>Nobody.</summary>
        Alone,

        /// <summary>Every transaction that only needs them not to change.</summary>
        Shared
    }

    /// <summary>The expression for the time of the database, in Unix milliseconds.</summary>
    protected abstract string Clock { get; }

    /// <summary>Whether a transaction failed only because of what others did at the same time, so that it can succeed when it runs again.</summary>
    internal virtual bool IsConflict(Exception error) => EfRelationalExceptionClassifier.IsUniqueConstraintViolation(error) ||
        EfRelationalExceptionClassifier.IsTransientWriteConflict(error);

    /// <summary>
    /// Deletes at most {2} of the tenant {0}'s job receipts that ended at {1} or earlier, and skips those that another host deletes.
    /// </summary>
    internal abstract string DeleteJobReceipts { get; }

    /// <summary>Gives the tenant {0} a horizon that no deleted event has reached, unless it has a horizon already.</summary>
    internal abstract string AddEventHorizon { get; }

    /// <summary>A context on the engine's tables that takes part in the connection and the transaction of <paramref name="db"/>.</summary>
    internal EngineDbContext Open(EngineDb db)
    {
        var context = Create(db.HostOptions);
        context.Database.SetDbConnection(db.Database.GetDbConnection());
        context.Database.SetCommandTimeout(db.Database.GetCommandTimeout());
        context.Database.AutoSavepointsEnabled = false;
        if (db.Database.CurrentTransaction is { } transaction)
            context.Database.UseTransaction(transaction.GetDbTransaction(), transaction.TransactionId);
        return context;
    }

    /// <summary>
    /// The rows of <typeparamref name="T"/> that <paramref name="where"/> finds. They don't change until the transaction ends, and
    /// others can hold them too.
    /// </summary>
    internal IQueryable<T> HoldShared<T>(EngineDbContext context, string where, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectHeld(Table<T>(context), where, RowHold.Shared)), values);

    /// <summary>The rows of <typeparamref name="T"/> that <paramref name="where"/> finds. Nobody else holds or changes them until the transaction ends.</summary>
    internal IQueryable<T> Hold<T>(EngineDbContext context, string where, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectHeld(Table<T>(context), where, RowHold.Alone)), values);

    /// <summary>
    /// The first <paramref name="count"/> rows of <typeparamref name="T"/> by <paramref name="order"/> that <paramref name="where"/> finds and nobody
    /// else holds. Nobody else holds or changes them until the transaction ends.
    /// </summary>
    internal IQueryable<T> HoldFree<T>(EngineDbContext context, string where, string order, int count, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectFree(Table<T>(context), where, order, count)), values);

    private static string Table<T>(EngineDbContext context) => $"\"{context.Model.FindEntityType(typeof(T))!.GetTableName()}\"";

    /// <summary>The rows of <typeparamref name="T"/> that belong to the workflows <paramref name="ids"/>, by its columns Partition and Actor.</summary>
    internal virtual IQueryable<T> OfWorkflows<T>(EngineDbContext context, string[] ids) where T : class
    {
        var workflows = context.Set<StoredActor>().Where(workflow => ids.Contains(workflow.Id));
        return context.Set<T>().Where(row => workflows.Any(workflow =>
            workflow.Partition == EF.Property<int>(row, nameof(JournalEntryEntity.Partition)) &&
            workflow.Id == EF.Property<string>(row, nameof(JournalEntryEntity.Actor))));
    }

    /// <summary>The messages, for a query that finds the pending ones of a partition by the time at which they are due.</summary>
    internal virtual IQueryable<StoredMessage> MessagesByDue(EngineDbContext context) => context.Set<StoredMessage>();

    /// <summary>The messages, for a query that finds the pending ones of a workflow.</summary>
    internal virtual IQueryable<StoredMessage> MessagesByTarget(EngineDbContext context) => context.Set<StoredMessage>();

    /// <summary>Whether nodes reach each other through a table, because the database can't notify its clients.</summary>
    internal virtual bool HasNodeSignals => false;

    /// <summary>Whether a query can take the first rows for each row of another table.</summary>
    internal virtual bool CanLimitPerRow => true;

    /// <summary>The statement that makes the queries of a transaction keep their plans, on a database that would plan them again and again.</summary>
    protected virtual string KeepPlans => "";

    /// <summary>The statement that makes the database end a transaction whose client is gone, on one that would keep it open.</summary>
    protected virtual string LimitIdleTime => "";

    /// <summary>Prepares a connection of the host for the engine's part in its transaction. Its pool gets it back as it was.</summary>
    internal virtual void Borrow(DbConnection connection) { }

    /// <summary>Begins a transaction whose queries all see the store as it is at the first one.</summary>
    internal abstract ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token);

    /// <summary>Ends what <see cref="BeginSnapshotAsync"/> began. The connection is as it was before.</summary>
    internal virtual ValueTask EndSnapshotAsync(DbConnection connection, DbTransaction snapshot) => snapshot.DisposeAsync();

    /// <summary>
    /// The first query of a snapshot: the time of the database, in Unix milliseconds. It refuses a store of another format.
    /// </summary>
    /// <param name="keepPlans">Whether the snapshot's queries keep one plan, whatever their parameters are.</param>
    internal virtual async Task<long> ReadSnapshotTimeAsync(EngineDb db, bool keepPlans, CancellationToken token)
    {
        try
        {
            var stamp = (await db.Database.SqlQueryRaw<SnapshotStamp>(Sql($"""
                {LimitIdleTime}{(keepPlans ? KeepPlans : "")}SELECT "StoreSchema", "MessageProtocol", "JournalCodec", {Clock} AS "Now"
                FROM "{StoreVersionEntity.Table}" WHERE "Id" = {StoreVersionEntity.MarkerId}
                """)).ToListAsync(token)).SingleOrDefault();
            RequireSnapshotFormat(db, stamp?.StoreSchema, stamp?.MessageProtocol, stamp?.JournalCodec);
            return stamp!.Now;
        }
        catch (DbException error) when (MissingVersionTable(error))
        {
            throw new StoreFormatException("The engine store version marker table is missing.", error);
        }
    }

    private sealed record SnapshotStamp(int StoreSchema, int MessageProtocol, int JournalCodec, long Now);

    /// <summary>Begins a transaction in which each query sees what is committed by then.</summary>
    /// <param name="readOnly">Whether the transaction writes nothing.</param>
    internal virtual Task<IDbContextTransaction> BeginAsync(EngineDb db, bool readOnly, CancellationToken token) =>
        db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);

    /// <summary>Refuses a store of another format, and keeps the format from changing until the transaction ends.</summary>
    internal abstract Task<StoreHead> HoldFormatAsync(EngineDb db, CancellationToken token);

    /// <summary>Does so in one query, which holds the version as <paramref name="hint"/> after the table or <paramref name="ending"/> says.</summary>
    protected async Task<StoreHead> HoldFormatAsync(EngineDb db, string hint, string ending, CancellationToken token)
    {
        try
        {
            var head = (await db.Database.SqlQueryRaw<HeldFormat>(Sql($"""
                {LimitIdleTime}SELECT version."StoreSchema", version."MessageProtocol", version."JournalCodec", {Clock} AS "Now", issuer."Key", issuer."PartitionCount"
                FROM "{StoreVersionEntity.Table}" version {hint} LEFT JOIN "elsa_engine_reference_issuer" issuer ON issuer."Singleton" = 1
                WHERE version."Id" = {StoreVersionEntity.MarkerId} {ending}
                """)).ToListAsync(token)).SingleOrDefault();
            RequireSnapshotFormat(db, head?.StoreSchema, head?.MessageProtocol, head?.JournalCodec);
            return new(head!.Now, head.Key is null ? null : new(head.Key, head.PartitionCount!.Value));
        }
        catch (DbException error) when (MissingVersionTable(error))
        {
            throw new StoreFormatException("The engine store version marker table is missing.", error);
        }
    }

    private sealed record HeldFormat(int StoreSchema, int MessageProtocol, int JournalCodec, long Now, byte[]? Key, int? PartitionCount);

    /// <summary>Holds names that need not be rows, such as the key of an event, until the transaction ends.</summary>
    internal abstract Task LockKeysAsync(EngineDb db, string[] keys, CancellationToken token);

    /// <summary>The time of the database, in Unix milliseconds.</summary>
    internal Task<long> ReadTimeAsync(EngineDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>(Sql($"SELECT {Clock} AS \"Value\"")).SingleAsync(token);

    /// <summary>
    /// Gives messages that are about to be added their place behind all others, on a database that does not number every new row itself.
    /// </summary>
    internal virtual Task NumberAsync(EngineDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token) => Task.CompletedTask;

    /// <summary>
    /// Adds messages behind all others, and saves everything else that changed in <paramref name="context"/>. A workflow gets its messages in the
    /// order of <paramref name="messages"/>.
    /// </summary>
    internal virtual async Task SaveMessagesAsync(EngineDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        await NumberAsync(context, messages, token);
        context.AddRange(messages);
        await context.SaveChangesAsync(token);
    }

    /// <summary>
    /// The same for a database that numbers every new row when it gets it. EF sends the rows of one save in any order, so each save has at most
    /// one message for a workflow.
    /// </summary>
    protected static async Task SaveMessagesInOrderAsync(EngineDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        var places = messages.GroupBy(message => message.Target).SelectMany(own => own.Select((message, place) => (message, place)))
            .ToLookup(row => row.place, row => row.message);
        // The order between workflows does not matter.
        for (var place = 0; place < Math.Max(1, places.Count); place++)
        {
            context.AddRange(places[place]);
            await context.SaveChangesAsync(token);
        }
    }

    /// <summary>What the list keeps of a workflow's header.</summary>
    internal RootListHeader ReadListHeader(string header)
    {
        var read = ReadRootListHeader(header);
        return read with { Type = ToDocument(read.Type), Labels = ToDocument(read.Labels) };
    }

    /// <summary><paramref name="json"/> as a JSON column can keep it.</summary>
    internal virtual string ToDocument(string json) => json;

    /// <summary>Whether a listed workflow has the type <paramref name="name"/>.</summary>
    internal virtual Expression<Func<ActorListItemEntity, bool>> HasType(string name)
    {
        var type = ToDocument(DurableKeyJson.Write(name));
        return run => run.Type == type;
    }

    /// <summary>
    /// Whether a listed workflow has a label. <paramref name="label"/> is the label as the list keeps it. No other text in the list contains it,
    /// because a quote within a label is escaped.
    /// </summary>
    internal virtual Expression<Func<ActorListItemEntity, bool>> HasLabel(string label) => run => run.Labels.Contains(label);

    protected abstract EngineDbContext Create(DbContextOptions<EngineDb> host);

    /// <summary>
    /// The options of the engine's context, with the interceptors and the logging of the host's context. They are made once for a host,
    /// because EF takes long to compare new ones.
    /// </summary>
    private protected sealed class SharedOptions<TContext>(Action<DbContextOptionsBuilder<TContext>> useDatabase) where TContext : DbContext
    {
        private readonly ConditionalWeakTable<DbContextOptions<EngineDb>, DbContextOptions<TContext>> _options = new();

        internal DbContextOptions<TContext> For(DbContextOptions<EngineDb> host) => _options.GetValue(host, host =>
        {
            var shared = host.FindExtension<CoreOptionsExtension>()!;
            var options = new DbContextOptionsBuilder<TContext>().UseLoggerFactory(shared.LoggerFactory);
            if (shared.Interceptors is { } interceptors) options.AddInterceptors(interceptors);
            useDatabase(options);
            return options.Options;
        });
    }

    private const string AddMissingHorizon =
        """INSERT INTO "elsa_engine_event_horizon" ("Tenant", "Through") VALUES ({0}, 0) ON CONFLICT ("Tenant") DO NOTHING""";

    private sealed class PostgreSqlDialect : EngineDialect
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

        protected override string Clock => RootClockMilliseconds;

        protected override string SelectHeld(string table, string where, RowHold hold) =>
            $"SELECT * FROM {table} WHERE {where} {(hold == RowHold.Shared ? "FOR SHARE" : "FOR UPDATE")}";

        protected override string SelectFree(string table, string where, string order, int count) =>
            $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count} FOR UPDATE SKIP LOCKED";

        internal override Task<StoreHead> HoldFormatAsync(EngineDb db, CancellationToken token) => PostgresFormatHold.HoldAsync(db, token);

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

        internal override string AddEventHorizon => AddMissingHorizon;

        internal override string DeleteJobReceipts => """
            WITH candidates AS MATERIALIZED (SELECT locator AS ctid FROM (SELECT ctid AS locator FROM "elsa_engine_worker_assignment"
            WHERE "Tenant"={0} AND "ReceiptUntil"<={1}
            ORDER BY "ReceiptUntil" LIMIT 64) bounded LIMIT {2}),
            due AS MATERIALIZED (SELECT t.ctid FROM candidates c JOIN "elsa_engine_worker_assignment" t ON t.ctid=c.ctid
                FOR UPDATE OF t SKIP LOCKED)
            DELETE FROM "elsa_engine_worker_assignment" a USING due
            WHERE a.ctid=due.ctid AND a."Tenant"={0} AND a."ReceiptUntil"<={1}
            """;

        protected override EngineDbContext Create(DbContextOptions<EngineDb> host) => new EnginePostgreSqlDbContext(_options.For(host));
    }

    /// <summary>SQLite has one writer at a time, so that every row a transaction reads is held.</summary>
    private sealed class SqliteDialect : EngineDialect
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

        protected override string Clock => SqliteCommitDialect.MillisecondClock;

        protected override string SelectHeld(string table, string where, RowHold hold) => $"SELECT * FROM {table} WHERE {where}";

        protected override string SelectFree(string table, string where, string order, int count) =>
            $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count}";

        // EF cannot begin a deferred transaction, the only one that does not take the place of the writer.
        internal override ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token) =>
            new(((SqliteConnection)connection).BeginTransaction(deferred: true));

        internal override async Task<long> ReadSnapshotTimeAsync(EngineDb db, bool keepPlans, CancellationToken token)
        {
            if (db.HoldsRoots) return (await ReadSqliteHeadAsync(db, token)).Now;
            // The snapshot begins when a query reads a table.
            var now = await db.Database.SqlQueryRaw<long>($"SELECT {Clock} AS \"Value\" FROM (SELECT count(*) FROM main.sqlite_schema)").SingleAsync(token);
            await RequireStoreVersionsAsync(db, token);
            return now;
        }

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
            return ReadSqliteHeadAsync(db, token);
        }

        internal override Task LockKeysAsync(EngineDb db, string[] keys, CancellationToken token) => Task.CompletedTask;

        internal override string AddEventHorizon => AddMissingHorizon;

        // The expiry index selects the page, and rowid seeks delete its rows.
        internal override string DeleteJobReceipts => """
            DELETE FROM "elsa_engine_worker_assignment" NOT INDEXED WHERE "Tenant"={0} AND "ReceiptUntil"<={1}
            AND rowid IN (SELECT rowid FROM "elsa_engine_worker_assignment"
            WHERE "Tenant"={0} AND "ReceiptUntil"<={1} ORDER BY "ReceiptUntil" LIMIT {2})
            """;

        protected override EngineDbContext Create(DbContextOptions<EngineDb> host) => new EngineSqliteDbContext(_options.For(host));
    }
}
