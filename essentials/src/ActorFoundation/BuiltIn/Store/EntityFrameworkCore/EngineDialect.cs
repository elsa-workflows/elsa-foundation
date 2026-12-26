using System.Data;
using System.Data.Common;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static Kernel.EntityFramework.EfStore;
using ActorListItemEntity = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.ActorListItemEntity;
using JournalEntryEntity = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.JournalEntryEntity;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// What each database writes in its own way for the parts of the store that query the engine's EF model. Everything else is one query
/// for every database.
/// </summary>
internal abstract class EngineDialect
{
    internal static EngineDialect For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgreSqlDialect.Instance
        : db.Database.IsSqlite() ? SqliteDialect.Instance
        : throw new NotSupportedException("The engine's store has no dialect for this database.");

    /// <summary>Ends a query that holds its rows of <paramref name="tables"/>, in that order, until the transaction ends.</summary>
    internal abstract string ForUpdate(params string[] tables);

    /// <summary>Ends a query on one table whose rows several transactions can hold together.</summary>
    protected abstract string ForShare { get; }

    /// <summary>Ends a query that holds its rows until the transaction ends, and skips those that another transaction holds.</summary>
    protected abstract string ForUpdateFree { get; }

    /// <summary>The expression for the time of the database, in Unix milliseconds.</summary>
    protected abstract string Clock { get; }

    /// <summary>Whether a statement failed because a row with the same unique key exists.</summary>
    internal abstract bool IsDuplicateKey(DbException error);

    /// <summary>Whether a save failed because a row with the same unique key exists.</summary>
    internal bool IsDuplicateKey(DbUpdateException error) => error.InnerException is DbException failure && IsDuplicateKey(failure);

    /// <summary>Whether the database rolled a transaction back because of what others did.</summary>
    protected virtual bool IsRolledBack(DbException error) => false;

    /// <summary>Whether a transaction failed only because of what others did at the same time, so that it can succeed when it runs again.</summary>
    internal bool IsConflict(Exception error)
    {
        // EF wraps an error of a query or a save.
        for (var cause = error; cause is not null; cause = cause.InnerException)
            if (cause is DbException failure && (IsDuplicateKey(failure) || IsRolledBack(failure))) return true;
        return false;
    }

    /// <summary>Whether a database did not answer for now, such as when it is busy or can't be reached.</summary>
    internal static bool IsUnavailable(Exception error)
    {
        for (var cause = error; cause is not null; cause = cause.InnerException)
            if (cause is TimeoutException or DbException { IsTransient: true } or SqliteException { SqliteErrorCode: 5 or 6 }) return true;
        return false;
    }

    /// <summary>
    /// Deletes at most {2} of the tenant {0}'s job receipts that ended at {1} or earlier, and skips those that another host deletes.
    /// </summary>
    internal abstract string DeleteJobReceipts { get; }

    /// <summary>Gives the tenant {0} a horizon that no deleted event has reached, unless it has a horizon already.</summary>
    internal abstract string AddEventHorizon { get; }

    /// <summary>A context on the engine's tables that takes part in the connection and the transaction of <paramref name="db"/>.</summary>
    internal ActorFoundationDbContext Open(KernelDb db)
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
    internal IQueryable<T> HoldShared<T>(ActorFoundationDbContext context, string where, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw($"SELECT * FROM \"{context.Model.FindEntityType(typeof(T))!.GetTableName()}\" WHERE {where} {ForShare}", values);

    /// <summary>The rows of <typeparamref name="T"/> that <paramref name="where"/> finds. Nobody else holds or changes them until the transaction ends.</summary>
    internal IQueryable<T> Hold<T>(ActorFoundationDbContext context, string where, params object[] values) where T : class
    {
        var table = $"\"{context.Model.FindEntityType(typeof(T))!.GetTableName()}\"";
        return context.Set<T>().FromSqlRaw($"SELECT * FROM {table} WHERE {where} {ForUpdate(table)}", values);
    }

    /// <summary>
    /// The first <paramref name="count"/> rows of <typeparamref name="T"/> by <paramref name="order"/> that <paramref name="where"/> finds and nobody
    /// else holds. Nobody else holds or changes them until the transaction ends.
    /// </summary>
    internal IQueryable<T> HoldFree<T>(ActorFoundationDbContext context, string where, string order, int count, params object[] values) where T : class
    {
        var table = $"\"{context.Model.FindEntityType(typeof(T))!.GetTableName()}\"";
        return context.Set<T>().FromSqlRaw($"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count} {ForUpdateFree}", values);
    }

    /// <summary>The rows of <typeparamref name="T"/> that belong to the workflows <paramref name="ids"/>, by its columns Partition and Actor.</summary>
    internal virtual IQueryable<T> OfWorkflows<T>(ActorFoundationDbContext context, string[] ids) where T : class
    {
        var workflows = context.Set<StoredActor>().Where(workflow => ids.Contains(workflow.Id));
        return context.Set<T>().Where(row => workflows.Any(workflow =>
            workflow.Partition == EF.Property<int>(row, nameof(JournalEntryEntity.Partition)) &&
            workflow.Id == EF.Property<string>(row, nameof(JournalEntryEntity.Actor))));
    }

    /// <summary>Whether a query can take the first rows for each row of another table.</summary>
    internal virtual bool CanLimitPerRow => true;

    /// <summary>The statement that makes the queries of a transaction keep their plans, on a database that would plan them again and again.</summary>
    protected virtual string KeepPlans => "";

    /// <summary>The statement that makes the database end a transaction whose client is gone, on one that would keep it open.</summary>
    protected virtual string LimitIdleTime => "";

    /// <summary>Begins a transaction whose queries all see the store as it is at the first one.</summary>
    internal abstract ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token);

    /// <summary>
    /// The first query of a snapshot: the time of the database, in Unix milliseconds. It refuses a store of another format.
    /// </summary>
    /// <param name="keepPlans">Whether the snapshot's queries keep one plan, whatever their parameters are.</param>
    internal virtual async Task<long> ReadSnapshotTimeAsync(KernelDb db, bool keepPlans, CancellationToken token)
    {
        try
        {
            var stamp = (await db.Database.SqlQueryRaw<SnapshotStamp>($"""
                {LimitIdleTime}{(keepPlans ? KeepPlans : "")}SELECT "StoreSchema", "MessageProtocol", "JournalCodec", {Clock} AS "Now"
                FROM "{StoreVersionEntity.Table}" WHERE "Id" = {StoreVersionEntity.MarkerId}
                """).ToListAsync(token)).SingleOrDefault();
            RequireSnapshotFormat(db, stamp?.StoreSchema, stamp?.MessageProtocol, stamp?.JournalCodec);
            return stamp!.Now;
        }
        catch (DbException error) when (MissingVersionTable(error))
        {
            throw new StoreFormatException("The kernel store version marker table is missing.", error);
        }
    }

    private sealed record SnapshotStamp(int StoreSchema, int MessageProtocol, int JournalCodec, long Now);

    /// <summary>Begins a transaction in which each query sees what is committed by then.</summary>
    /// <param name="readOnly">Whether the transaction writes nothing.</param>
    internal virtual Task<IDbContextTransaction> BeginAsync(KernelDb db, bool readOnly, CancellationToken token) =>
        db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);

    /// <summary>Refuses a store of another format, and keeps the format from changing until the transaction ends.</summary>
    internal abstract Task<StoreHead> HoldFormatAsync(KernelDb db, CancellationToken token);

    /// <summary>Holds names that need not be rows, such as the key of an event, until the transaction ends.</summary>
    internal abstract Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token);

    /// <summary>The time of the database, in Unix milliseconds.</summary>
    internal Task<long> ReadTimeAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>($"SELECT {Clock} AS \"Value\"").SingleAsync(token);

    /// <summary>
    /// Gives messages that are about to be added their place behind all others. A database that numbers rows itself does so in the order in which it
    /// gets them, and EF sends the rows of one save in any order.
    /// </summary>
    internal abstract Task NumberAsync(ActorFoundationDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token);

    /// <summary>What the list keeps of a workflow's header.</summary>
    internal RootListHeader ReadListHeader(string header)
    {
        var read = ReadRootListHeader(header);
        return read with { Type = ToDocument(read.Type), Labels = ToDocument(read.Labels) };
    }

    /// <summary><paramref name="json"/> as a JSON column can keep it.</summary>
    internal virtual string ToDocument(string json) => json;

    /// <summary>
    /// Whether a listed workflow has a label. <paramref name="label"/> is the label as the list keeps it. No other text in the list contains it,
    /// because a quote within a label is escaped.
    /// </summary>
    internal virtual Expression<Func<ActorListItemEntity, bool>> HasLabel(string label) => run => run.Labels.Contains(label);

    protected abstract ActorFoundationDbContext Create(DbContextOptions<KernelDb> host);

    /// <summary>
    /// The options of the engine's context, with the interceptors and the logging of the host's context. They are made once for a host,
    /// because EF takes long to compare new ones.
    /// </summary>
    private sealed class SharedOptions<TContext>(Action<DbContextOptionsBuilder<TContext>> useDatabase) where TContext : DbContext
    {
        private readonly ConditionalWeakTable<DbContextOptions<KernelDb>, DbContextOptions<TContext>> _options = new();

        internal DbContextOptions<TContext> For(DbContextOptions<KernelDb> host) => _options.GetValue(host, host =>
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

        private readonly SharedOptions<ActorFoundationPostgreSqlDbContext> _options = new(options => options.UseNpgsql());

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

        protected override string ForShare => "FOR SHARE";

        protected override string ForUpdateFree => "FOR UPDATE SKIP LOCKED";

        internal override Task<StoreHead> HoldFormatAsync(KernelDb db, CancellationToken token) => PostgresFormatHold.HoldAsync(db, token);

        // Every transaction takes its locks in the order of their numbers, also when two names share one.
        internal override Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token) =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_catalog.pg_advisory_xact_lock(ordered.lock_id)
                FROM (SELECT DISTINCT pg_catalog.hashtextextended(key COLLATE "C", 625728219) AS lock_id
                    FROM unnest({keys}::text[]) AS waits(key)) ordered
                ORDER BY ordered.lock_id
                """, token);

        internal override async Task NumberAsync(ActorFoundationDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
        {
            // The order between workflows does not matter.
            if (messages.DistinctBy(message => message.Target).Count() == messages.Count) return;
            var places = await context.Database.SqlQuery<long>($"""
                SELECT nextval(pg_get_serial_sequence('elsa_engine_message', 'Seq')) AS "Value" FROM generate_series(1, {messages.Count})
                """).ToListAsync(token);
            places.Sort();
            foreach (var (message, place) in messages.Zip(places)) message.Seq = place;
        }

        internal override bool IsDuplicateKey(DbException error) => error.SqlState == PostgresErrorCodes.UniqueViolation;

        protected override bool IsRolledBack(DbException error) =>
            error.SqlState is PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure;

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

        protected override ActorFoundationDbContext Create(DbContextOptions<KernelDb> host) => new ActorFoundationPostgreSqlDbContext(_options.For(host));
    }

    /// <summary>SQLite has one writer at a time, so that every row a transaction reads is held.</summary>
    private sealed class SqliteDialect : EngineDialect
    {
        // SQLITE_CONSTRAINT_UNIQUE
        private const int UniqueViolation = 2067;

        internal static readonly SqliteDialect Instance = new();

        private readonly SharedOptions<ActorFoundationSqliteDbContext> _options = new(options => options.UseSqlite());

        internal override string ForUpdate(params string[] tables) => "";

        internal override async Task NumberAsync(ActorFoundationDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
        {
            if (messages.Count == 0) return;
            var stored = await context.Set<StoredMessage>().MaxAsync(row => (long?)row.Seq, token) ?? 0;
            var added = context.ChangeTracker.Entries<StoredMessage>().Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity.Seq);
            var last = added.Append(stored).Max();
            foreach (var message in messages) message.Seq = ++last;
        }

        // SQLite would read the whole table for the query of the other databases. This one uses the index on both columns.
        internal override IQueryable<T> OfWorkflows<T>(ActorFoundationDbContext context, string[] ids)
        {
            var partitions = ids.Select(id => new InstanceRef(id).Partition).Distinct().ToArray();
            return context.Set<T>().Where(row => partitions.Contains(EF.Property<int>(row, nameof(JournalEntryEntity.Partition))) &&
                ids.Contains(EF.Property<string>(row, nameof(JournalEntryEntity.Actor))));
        }

        internal override bool CanLimitPerRow => false;

        protected override string Clock => SqliteCommitDialect.MillisecondClock;

        protected override string ForShare => "";

        protected override string ForUpdateFree => "";

        // EF cannot begin a deferred transaction, the only one that does not take the place of the writer.
        internal override ValueTask<DbTransaction> BeginSnapshotAsync(DbConnection connection, CancellationToken token) =>
            new(((SqliteConnection)connection).BeginTransaction(deferred: true));

        internal override async Task<long> ReadSnapshotTimeAsync(KernelDb db, bool keepPlans, CancellationToken token)
        {
            // The snapshot begins when a query reads a table.
            var now = await db.Database.SqlQueryRaw<long>($"SELECT {Clock} AS \"Value\" FROM (SELECT count(*) FROM main.sqlite_schema)").SingleAsync(token);
            await RequireSqliteOperationalFormatAsync(db, token);
            return now;
        }

        internal override async Task<IDbContextTransaction> BeginAsync(KernelDb db, bool readOnly, CancellationToken token)
        {
            await db.Database.OpenConnectionAsync(token);
            token.ThrowIfCancellationRequested();
            if (!readOnly) return await base.BeginAsync(db, readOnly, token);
            // The connection ends this transaction when it closes.
            return (await db.Database.UseTransactionAsync(await BeginSnapshotAsync(db.Database.GetDbConnection(), token), token))!;
        }

        // No other connection can change the format while this one writes.
        internal override async Task<StoreHead> HoldFormatAsync(KernelDb db, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            await RequireSqliteOperationalFormatAsync(db, token);
            await using var engine = Open(db);
            return new(await ReadTimeAsync(db, token), await StoreIssuer.FindAsync(engine, token));
        }

        internal override Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token) => Task.CompletedTask;

        internal override bool IsDuplicateKey(DbException error) => error is SqliteException { SqliteExtendedErrorCode: UniqueViolation };

        internal override string AddEventHorizon => AddMissingHorizon;

        // The expiry index selects the page, and rowid seeks delete its rows.
        internal override string DeleteJobReceipts => """
            DELETE FROM "elsa_engine_worker_assignment" NOT INDEXED WHERE "Tenant"={0} AND "ReceiptUntil"<={1}
            AND rowid IN (SELECT rowid FROM "elsa_engine_worker_assignment"
            WHERE "Tenant"={0} AND "ReceiptUntil"<={1} ORDER BY "ReceiptUntil" LIMIT {2})
            """;

        protected override ActorFoundationDbContext Create(DbContextOptions<KernelDb> host) => new ActorFoundationSqliteDbContext(_options.For(host));
    }
}
