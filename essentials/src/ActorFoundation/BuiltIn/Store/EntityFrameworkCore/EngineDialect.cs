using System.Data.Common;
using System.Runtime.CompilerServices;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static Kernel.EntityFramework.EfStore;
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

    /// <summary>The expression for the time of the database, in Unix milliseconds.</summary>
    protected abstract string Clock { get; }

    /// <summary>Lets one transaction at a time go on with <paramref name="name"/>. The others wait here until it ends.</summary>
    internal abstract Task TakeTurnAsync(KernelDb db, string name, CancellationToken token);

    /// <summary>Whether a statement failed because a row with the same unique key exists.</summary>
    internal abstract bool IsDuplicateKey(DbException error);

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
    /// Begins a transaction for reading that holds the format of the store. On a database with one writer at a time, it does not keep a
    /// writer out.
    /// </summary>
    internal async Task<IDbContextTransaction> BeginReadAsync(KernelDb db, CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        var transaction = await StartReadAsync(db, token);
        try
        {
            await HoldFormatAsync(db, token);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    protected virtual Task<IDbContextTransaction> StartReadAsync(KernelDb db, CancellationToken token) => db.Database.BeginTransactionAsync(token);

    /// <summary>Refuses a store of another format, and keeps the format from changing until the transaction ends.</summary>
    protected abstract Task HoldFormatAsync(KernelDb db, CancellationToken token);

    /// <summary>Holds names that need not be rows, such as the key of an event, until the transaction ends.</summary>
    internal abstract Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token);

    /// <summary>The time of the database, in Unix milliseconds.</summary>
    internal Task<long> ReadTimeAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<long>($"SELECT {Clock} AS \"Value\"").SingleAsync(token);

    /// <summary>
    /// Gives messages that are about to be added their place behind all others, on a database that does not number them itself.
    /// </summary>
    internal virtual Task NumberAsync(ActorFoundationDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token) => Task.CompletedTask;

    /// <summary>What the list keeps of a workflow's header.</summary>
    internal abstract RootListHeader ReadListHeader(string header);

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

        internal override Task TakeTurnAsync(KernelDb db, string name, CancellationToken token) =>
            RootAdmissionStatements.For(db).LockKeysAsync(db, [name], token);

        internal override RootListHeader ReadListHeader(string header) => ReadRootListHeader(header).ForJsonb();

        protected override string Clock => RootClockMilliseconds;

        protected override string ForShare => "FOR SHARE";

        protected override Task HoldFormatAsync(KernelDb db, CancellationToken token) => RootAdmissionStatements.For(db).LockFormatAsync(db, token);

        internal override Task LockKeysAsync(KernelDb db, string[] keys, CancellationToken token) =>
            RootAdmissionStatements.For(db).LockKeysAsync(db, keys, token);

        internal override bool IsDuplicateKey(DbException error) => error.SqlState == PostgresErrorCodes.UniqueViolation;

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

        internal override Task TakeTurnAsync(KernelDb db, string name, CancellationToken token) => Task.CompletedTask;

        internal override async Task NumberAsync(ActorFoundationDbContext context, IReadOnlyList<StoredMessage> messages, CancellationToken token)
        {
            if (messages.Count == 0) return;
            var stored = await context.Set<StoredMessage>().MaxAsync(row => (long?)row.Seq, token) ?? 0;
            var added = context.ChangeTracker.Entries<StoredMessage>().Where(entry => entry.State == EntityState.Added).Select(entry => entry.Entity.Seq);
            var last = added.Append(stored).Max();
            foreach (var message in messages) message.Seq = ++last;
        }

        internal override RootListHeader ReadListHeader(string header) => ReadRootListHeader(header);

        protected override string Clock => SqliteCommitDialect.MillisecondClock;

        protected override string ForShare => "";

        protected override async Task<IDbContextTransaction> StartReadAsync(KernelDb db, CancellationToken token)
        {
            var transaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
            return new ReadTransaction((await db.Database.UseTransactionAsync(transaction, token))!, transaction);
        }

        protected override Task HoldFormatAsync(KernelDb db, CancellationToken token) => RequireSqliteOperationalFormatAsync(db, token);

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

        /// <summary>
        /// A deferred transaction, which reads one snapshot and never waits for the writer. EF cannot begin one, and it does not end a
        /// transaction that it did not begin.
        /// </summary>
        private sealed class ReadTransaction(IDbContextTransaction transaction, SqliteTransaction owned) : IDbContextTransaction
        {
            public Guid TransactionId => transaction.TransactionId;

            public void Commit() => transaction.Commit();

            public Task CommitAsync(CancellationToken cancellationToken = default) => transaction.CommitAsync(cancellationToken);

            public void Rollback() => transaction.Rollback();

            public Task RollbackAsync(CancellationToken cancellationToken = default) => transaction.RollbackAsync(cancellationToken);

            public void Dispose()
            {
                transaction.Dispose();
                owned.Dispose();
            }

            public async ValueTask DisposeAsync()
            {
                await transaction.DisposeAsync();
                await owned.DisposeAsync();
            }
        }
    }
}
