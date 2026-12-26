using System.Data;
using System.Data.Common;
using System.Globalization;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>Takes on MySQL that wait for a full connection pool, and a pooled session that the server ended because it idled.</summary>
internal static class PooledSessionChecks
{
    private const string Actor = "0/pooled";
    private static readonly long IdleLimit = (long)Defaults.Lease.TotalSeconds;
    private static readonly TimeSpan Steady = TimeSpan.FromSeconds(30);

    // Hold the only connection in the store's actual pool. A late checkout must never start a transaction.
    internal static async Task RunBusyPool(string connection, Func<string, IInterceptor[], EfStore> open)
    {
        var settings = new MySqlConnectionStringBuilder(connection) { Pooling = true, MaximumPoolSize = 1, ConnectionTimeout = 12 };
        var observer = new Checkout();
        var store = open(settings.ConnectionString, [observer]);
        var warm = await store.TakeAsync(0, "warm", Steady);
        Check.That(warm is not null && observer.Pool is not null, "an ordinary take opened the engine pool");
        await using var held = new MySqlConnection(observer.Pool!);
        await held.OpenAsync();
        Check.That(held.ServerThread == observer.Session, "the only engine session is held");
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
                Check.That(!attempt.IsCompleted && !wait.Disposed.Task.IsCompleted, "the caller cancelled a pending checkout");
                caller.Cancel();
            }
            try
            {
                await attempt.WaitAsync(TimeSpan.FromSeconds(3));
                throw new InvalidOperationException("The blocked checkout returned a lease.");
            }
            catch (Elsa.Workflows.Engine.Durable.StoreException error) when (!cancel && error.Failure == Elsa.Workflows.Engine.Durable.Failure.Transient) { }
            catch (OperationCanceledException error) when (cancel && error.CancellationToken == caller.Token) { }
            Check.That(held.State == ConnectionState.Open, cancel ? "caller cancellation completed while the pool was full" : "lease expired while the pool was full");
        }
        await held.CloseAsync();
        foreach (var wait in waits)
        {
            await wait.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check.That(wait.Transactions == 0, "the abandoned checkout finished without starting a transaction");
        }
        var successor = await store.TakeAsync(1, "successor", Steady);
        Check.That(successor is { Epoch: 1, Position: 0 }, "late checkouts left ownership and position unchanged");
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

    /// <summary>The server ends the engine's idle pooled session; the next owner gets another one from the same pool.</summary>
    internal static async Task RunExpiry(string connection, Func<string, IInterceptor, EfStore> open)
    {
        var shared = new MySqlConnectionStringBuilder(connection) { Pooling = true, MaximumPoolSize = 1 }.ConnectionString;
        var seen = new Session();
        var store = open(shared, seen);
        var held = await store.TakeAsync(0, "stalled", TimeSpan.FromSeconds(4)) ?? throw new InvalidOperationException("The first take failed.");
        Check.That((await store.CommitAsync(Batch(held, 1, Steady))).Landed, "a commit landed");
        var first = seen.Id;
        Check.That((await store.CommitAsync(Batch(held with { Position = 1 }, 2, Steady))).Landed && seen.Id == first, $"the next commit reused pooled session {first}");
        await Task.Delay(TimeSpan.FromSeconds(IdleLimit + 1));
        await using var observer = new MySqlConnection(connection);
        await observer.OpenAsync();
        Check.That(await ReadAsync(observer, $"SELECT COUNT(*) FROM performance_schema.threads WHERE PROCESSLIST_ID = {first}") == "0", $"the server ended session {first}");
        var next = await store.TakeAsync(0, "successor", Steady) ?? throw new InvalidOperationException("The successor could not take the partition.");
        Check.That(seen.Id != first && next.Epoch > held.Epoch && next.Position == 2, $"session {seen.Id} replaced {first}: epoch {held.Epoch} became {next.Epoch} at position {next.Position}");
        Check.That(!(await store.CommitAsync(Batch(held with { Position = 2 }, 3, Steady))).Landed, "the first owner is refused");
        Check.That((await store.CommitAsync(Batch(next, 3, Steady))).Landed, "the successor committed");
    }

    private static async Task<string> ReadAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
    }

    internal static CommitBatch Batch(Lease owned, long revision, TimeSpan lease) => new(0, owned.Epoch, owned.Position, lease, false,
        [Make.Turn(Actor, Make.Row(Actor, revision), expected: revision == 1 ? null : revision - 1)], [], []);

    /// <summary>The server session on which the engine last committed.</summary>
    private sealed class Session : DbTransactionInterceptor
    {
        internal int Id { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            Id = ((MySqlConnection)transaction.Connection!).ServerThread;
            return new(result);
        }
    }
}
