using System.Data;
using System.Data.Common;
using System.Globalization;
using Kernel.EntityFramework;
using Kernel.Store.Conformance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;

namespace Kernel.Ef.Conformance;

/// <summary>
/// #6509: the kernel's MySQL sessions carry a short idle limit, and an application in the same process may use the same
/// connection string. Every pool here holds one connection, so a session the kernel gives back is the one the application gets.
/// </summary>
internal static class PooledSessionChecks
{
    private const string Actor = "0/pooled";
    private const string Limits = "SELECT CONCAT(@@SESSION.wait_timeout, '/', @@SESSION.innodb_lock_wait_timeout)";
    private const string LastCommit = "last commit";
    private const string Own = "1234/77";
    private static readonly TimeSpan Steady = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(2200);

    /// <summary>The application and the kernel are given the same connection string.</summary>
    internal static async Task<int> RunShared(string connection, bool? reset, Func<string, IInterceptor, EfStore> open)
    {
        var what = reset is null ? "default reset" : $"reset={reset}";
        var settings = new MySqlConnectionStringBuilder(connection) { Pooling = true, MaximumPoolSize = 1 };
        if (reset is { } value) settings.ConnectionReset = value;
        var shared = settings.ConnectionString;
        await using var app = new MySqlConnection(shared);
        await app.OpenAsync();
        var defaults = await ReadAsync(app, Limits);
        await ExecuteAsync(app, "CREATE TABLE App (Id INT PRIMARY KEY)");
        await SetOwnLimitsAsync(app);
        var appSession = app.ServerThread;
        await app.CloseAsync();
        // With reset the driver clears the application's own setting too, at each checkout.
        var expected = reset is true ? defaults : Own;

        var failures = 0;
        var seen = new Session();
        await foreach (var (operation, limit) in OperateAsync(open(shared, seen), seen))
        {
            failures += Check(seen.Limit == limit, $"{what}: {operation} ran under the kernel's idle limit of {limit} s (session {seen.Id})");
            await app.OpenAsync();
            var limits = await ReadAsync(app, Limits);
            failures += Check(limits == expected, $"{what}: after {operation} the application has limits {limits}, expected {expected} (application session {app.ServerThread}, kernel session {seen.Id})");
            if (operation == LastCommit)
            {
                failures += Check(app.ServerThread == appSession, $"{what}: the application still reuses its pooled session {appSession}");
                return failures + await IdleTransactionAsync(app, what);
            }
            await app.CloseAsync();
        }
        return failures;
    }

    /// <summary>The host's factory hands the kernel a connection object of its own: never opened, opened before, or open.</summary>
    internal static async Task<int> RunSupplied(string connection, string kind, bool? reset, bool pooling, Func<DbConnection, IInterceptor, EfStore> open)
    {
        var what = $"supplied {kind} connection, " + (pooling ? reset is null ? "default reset" : $"reset={reset}" : "no pooling");
        var settings = new MySqlConnectionStringBuilder(connection) { Pooling = pooling, MaximumPoolSize = 1 };
        if (reset is { } value) settings.ConnectionReset = value;
        await using var supplied = new MySqlConnection(settings.ConnectionString);
        await using (var first = new MySqlConnection(settings.ConnectionString))
        {
            await first.OpenAsync();
            await ExecuteAsync(first, "CREATE TABLE App (Id INT PRIMARY KEY)");
            await SetOwnLimitsAsync(first);
        }
        if (kind != "new") await supplied.OpenAsync();
        if (kind == "open") await SetOwnLimitsAsync(supplied);
        var original = kind == "new" || reset is true && kind == "used" ? null : await ReadAsync(supplied, Limits);
        var session = kind == "open" ? supplied.ServerThread : 0;
        if (kind == "used") await supplied.CloseAsync();
        var (state, text) = (supplied.State, supplied.ConnectionString);

        var failures = 0;
        var seen = new Session();
        await foreach (var (operation, limit) in OperateAsync(open(supplied, seen), seen))
        {
            failures += Check(seen.Limit == limit, $"{what}: {operation} ran under the kernel's idle limit of {limit} s (session {seen.Id})");
            failures += Check(supplied.State == state && supplied.ConnectionString == text, $"{what}: {operation} left its state and settings alone");
            if (supplied.State != ConnectionState.Open) await supplied.OpenAsync();
            var limits = await ReadAsync(supplied, Limits);
            var expected = original ?? (reset is true || !pooling ? await ReadAsync(supplied, Limits.Replace("SESSION", "GLOBAL")) : Own);
            failures += Check(limits == expected, $"{what}: after {operation} it has limits {limits}, expected {expected} (its session {supplied.ServerThread}, kernel session {seen.Id})");
            if (kind == "open") failures += Check(supplied.ServerThread == session, $"{what}: {operation} kept its session {session}");
            if (operation == LastCommit) return failures + await IdleTransactionAsync(supplied, what);
            if (state != ConnectionState.Open) await supplied.CloseAsync();
            text = supplied.ConnectionString;       // without its password, now that it has been open
        }
        return failures;
    }

    // Hold the only connection in the store's actual pool. A late checkout must never start a transaction.
    internal static async Task RunBusyPool(string connection, Func<string, IInterceptor[], EfStore> open)
    {
        var settings = new MySqlConnectionStringBuilder(connection) { Pooling = true, MaximumPoolSize = 1, ConnectionTimeout = 12 };
        var observer = new Checkout();
        var store = open(settings.ConnectionString, [observer]);
        var warm = await store.TakeAsync(0, "warm", Steady);
        Require(warm is not null && observer.Pool is not null, "an ordinary take opened the kernel pool");
        await using var held = new MySqlConnection(observer.Pool!);
        await held.OpenAsync();
        Require(held.ServerThread == observer.Session, "the only kernel session is held");
        var waits = new List<Checkout>();
        foreach (var cancel in new[] { false, true })
        {
            var wait = new Checkout();
            waits.Add(wait);
            var blocked = open(settings.ConnectionString, [wait, new TransactionObserver(wait)]);
            using var caller = new CancellationTokenSource();
            var lease = cancel ? Steady : TimeSpan.FromSeconds(1);
            var attempt = Task.Run(() => blocked.TakeAsync(new[] { 1 }, "blocked", lease, caller.Token).AsTask());
            await wait.Opening.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (cancel)
            {
                // Let the pre-open interceptor return while the only physical connection is still held.
                await Task.Delay(TimeSpan.FromMilliseconds(350));
                Require(!attempt.IsCompleted && !wait.Disposed.Task.IsCompleted, "the caller cancelled a pending checkout");
                caller.Cancel();
            }
            try
            {
                await attempt.WaitAsync(TimeSpan.FromSeconds(3));
                throw new InvalidOperationException("The blocked checkout returned a lease.");
            }
            catch (Kernel.Durable.StoreException error) when (!cancel && error.Failure == Kernel.Durable.Failure.Transient) { }
            catch (OperationCanceledException error) when (cancel && error.CancellationToken == caller.Token) { }
            Require(held.State == ConnectionState.Open, cancel ? "caller cancellation completed while the pool was full" : "lease expired while the pool was full");
        }
        await held.CloseAsync();
        foreach (var wait in waits)
        {
            await wait.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(wait.Transactions == 0, "the abandoned checkout finished without starting a transaction");
        }
        var successor = await store.TakeAsync(1, "successor", Steady);
        Require(successor is { Epoch: 1, Position: 0 }, "late checkouts left ownership and position unchanged");
    }

    private sealed class TransactionObserver(Checkout wait) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
            TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref wait.Transactions);
            return new(result);
        }
    }

    private sealed class Checkout : DbConnectionInterceptor
    {
        internal int Transactions;
        internal TaskCompletionSource Opening { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private DbConnection? _opening;
        internal string? Pool { get; private set; }
        internal int Session { get; private set; }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            _opening = connection;
            Pool = connection.ConnectionString;
            Opening.TrySetResult();
            return new(result);
        }

        public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Session = ((MySqlConnection)connection).ServerThread;
            return Task.CompletedTask;
        }

        public override Task ConnectionDisposedAsync(DbConnection connection, ConnectionEndEventData eventData)
        {
            if (ReferenceEquals(connection, _opening)) Disposed.TrySetResult();
            return Task.CompletedTask;
        }
    }

    /// <summary>The server ends the kernel's idle pooled session; the next owner gets another one from the same pool.</summary>
    internal static async Task RunExpiry(string connection, Func<string, IInterceptor, EfStore> open)
    {
        var shared = new MySqlConnectionStringBuilder(connection) { Pooling = true, MaximumPoolSize = 1 }.ConnectionString;
        var seen = new Session();
        var store = open(shared, seen);
        var held = await store.TakeAsync(0, "stalled", TimeSpan.FromSeconds(4)) ?? throw new InvalidOperationException("The first take failed.");
        Require((await store.CommitAsync(Batch(held, 1, Steady))).Landed, "a commit landed");
        var first = seen.Id;
        Require((await store.CommitAsync(Batch(held with { Position = 1 }, 2, Short))).Landed && seen.Id == first, $"the next commit reused pooled session {first}");
        await Task.Delay(TimeSpan.FromMilliseconds(4600));
        await using var observer = new MySqlConnection(connection);
        await observer.OpenAsync();
        Require(await ReadAsync(observer, $"SELECT COUNT(*) FROM performance_schema.threads WHERE PROCESSLIST_ID = {first}") == "0", $"the server ended session {first}");
        var next = await store.TakeAsync(0, "successor", Steady) ?? throw new InvalidOperationException("The successor could not take the partition.");
        Require(seen.Id != first && next.Epoch > held.Epoch && next.Position == 2, $"session {seen.Id} replaced {first}: epoch {held.Epoch} became {next.Epoch} at position {next.Position}");
        Require(!(await store.CommitAsync(Batch(held with { Position = 2 }, 3, Steady))).Landed, "the first owner is refused");
        Require((await store.CommitAsync(Batch(next, 3, Steady))).Landed, "the successor committed");
    }

    /// <summary>
    /// Every kernel operation that limits its session, one at a time. The expected limit is in seconds. The idle transaction
    /// follows the last commit, because losing it ends the connection under observation.
    /// </summary>
    private static async IAsyncEnumerable<(string Operation, long Limit)> OperateAsync(EfStore store, Session seen)
    {
        var held = await store.TakeAsync(0, "pooled", Steady) ?? throw new InvalidOperationException("The take failed.");
        yield return ("take", 30);
        held = await store.RetakeAsync(0, "pooled", held.Epoch, Steady) ?? throw new InvalidOperationException("The retake failed.");
        yield return ("retake", 30);
        await store.NodeHeartbeatAsync("pooled", Steady, Steady);
        yield return ("heartbeat", 30);
        if (!(await store.CommitAsync(Batch(held, 1, Short))).Landed) throw new InvalidOperationException("The commit did not land.");
        yield return ("commit", 1);
        if (!await store.ProjectAsync(0, 0, 1, await store.ReadJournalAsync(0, 0, 1))) throw new InvalidOperationException("The projection did not move.");
        yield return ("projection", 10);
        // Refused at its fence: no COMMIT, and the session goes back all the same.
        if ((await store.CommitAsync(Batch(held with { Epoch = held.Epoch - 1, Position = 1 }, 2, Short))).Landed) throw new InvalidOperationException("A stale owner committed.");
        yield return ("refused commit", 10);
        if (!(await store.CommitAsync(Batch(held with { Position = 1 }, 2, Short))).Landed) throw new InvalidOperationException("The last commit did not land.");
        yield return (LastCommit, 1);
    }

    private static async Task<int> IdleTransactionAsync(MySqlConnection connection, string what)
    {
        var expectation = $"{what}: the application committed after {Idle.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s idle";
        try
        {
            await using var transaction = await connection.BeginTransactionAsync();
            await ExecuteAsync(connection, "INSERT INTO App VALUES (1)");
            await Task.Delay(Idle);
            var read = await ReadAsync(connection, "SELECT COUNT(*) FROM App");
            await transaction.CommitAsync();
            return Check(read == "1" && await ReadAsync(connection, "SELECT COUNT(*) FROM App WHERE Id = 1") == "1", expectation);
        }
        catch (MySqlException error)
        {
            Check(false, $"{expectation} (MySQL error {error.Number})");
            try { await connection.CloseAsync(); } catch (MySqlException) { }       // the driver cannot close a session it lost in a read
            return 1;
        }
    }

    private static Task SetOwnLimitsAsync(MySqlConnection connection) =>
        ExecuteAsync(connection, "SET SESSION wait_timeout = 1234, SESSION innodb_lock_wait_timeout = 77");

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<string> ReadAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
    }

    internal static CommitBatch Batch(Lease owned, long revision, TimeSpan lease) => new(0, owned.Epoch, owned.Position, lease, false,
        [Make.Turn(Actor, Make.Row(Actor, revision, "{}"), expected: revision == 1 ? null : revision - 1, journal: "[]")], [], []);

    private static int Check(bool condition, string expectation)
    {
        Console.WriteLine($"{(condition ? "ok" : "FAILED")} {expectation}");
        return condition ? 0 : 1;
    }

    private static void Require(bool condition, string expectation)
    {
        if (Check(condition, expectation) != 0) throw new InvalidOperationException(expectation);
    }

    /// <summary>The server session the kernel last committed on, and that session's idle limit at that moment.</summary>
    private sealed class Session : DbTransactionInterceptor
    {
        internal int Id { get; private set; }
        internal long Limit { get; private set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            var connection = (MySqlConnection)transaction.Connection!;
            Id = connection.ServerThread;
            await using var command = new MySqlCommand("SELECT @@SESSION.wait_timeout", connection, (MySqlTransaction)transaction);
            Limit = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            return result;
        }
    }
}
