using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Ends the server session of one MySQL transaction when its call is cancelled or outlasts its lease (#6509), so the
/// server rolls the transaction back and releases its locks while this process stays alive. Connector/NET 26.7 cannot do
/// it: its asynchronous reads neither observe a token nor end at the command timeout, and after a late answer it reads
/// the rest of that packet as a new one and waits, with the transaction open. Its own KILL QUERY leaves the transaction open too.
/// KILL CONNECTION needs no privilege for the account's own sessions, and the closed socket is what makes the driver return.
/// While a session runs a trigger or procedure that another account defined, MySQL refuses the KILL (1095): it is sent again
/// each second and lands when that body ends.
/// </summary>
internal sealed class MySqlSessionAbort : IDisposable
{
    private const uint AttemptSeconds = 5;
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1);
    private readonly object _sync = new();
    private readonly CancellationTokenSource _deadline = new();
    private readonly CancellationTokenRegistration _onDeadline, _onCaller;
    private (int Session, string Connection)? _target;
    private Task? _killing, _pendingOpen;
    private readonly TaskCompletionSource _openingCancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Connector/NET can keep waiting for a pooled connection after cancellation. The opening operation
    // must finish with its own context. No transaction or user code runs in the abandoned operation.
    internal readonly struct Context(EngineDb db, MySqlSessionAbort? owner) : IAsyncDisposable
    {
        internal EngineDb Database => db;

        public ValueTask DisposeAsync()
        {
            if (owner?._pendingOpen is not { } opening) return db.DisposeAsync();
            _ = DisposeAfterOpenAsync(opening, db);
            return ValueTask.CompletedTask;
        }

        private static async Task DisposeAfterOpenAsync(Task opening, EngineDb database)
        {
            try { await opening.ConfigureAwait(false); }
            catch (Exception) { } // The caller already observed cancellation or expiry.
            try { await database.DisposeAsync().ConfigureAwait(false); }
            catch (Exception) { } // A failed checkout may already have lost the connection.
        }
    }
    private bool _aborted, _commitSent;

    internal MySqlSessionAbort(TimeSpan budget, CancellationToken caller)
    {
        _onDeadline = _deadline.Token.Register(Abort);
        _onCaller = caller.Register(Abort);
        Arm(budget);
    }

    /// <summary>The session was ended, or is about to be: whatever the call threw is a consequence of that.</summary>
    internal bool Aborted { get { lock (_sync) return _aborted; } }

    /// <summary>COMMIT may have reached the server. While this is false an aborted transaction cannot have committed.</summary>
    internal bool CommitSent { get { lock (_sync) return _commitSent; } }

    /// <summary>
    /// Opens the context's connection and covers its session until the result is disposed. Dispose it after the transaction
    /// and before the context: the connection stays checked out until then, so a late KILL cannot reach the pool's next user.
    /// </summary>
    internal async Task<IAsyncDisposable> CoverAsync(EngineDb db, CancellationToken cancellationToken)
    {
        var ownPool = MySqlSessionLimits.UseOwnPool(db);
        var connection = (MySqlConnection)db.Database.GetDbConnection();
        var settings = new MySqlConnectionStringBuilder(connection.ConnectionString)      // read before the open, which hides the password
        {
            Pooling = false, ConnectionTimeout = AttemptSeconds, DefaultCommandTimeout = AttemptSeconds
        };
        if (ownPool)
        {
            // The driver can wait synchronously for a slot. Only abandon a store-owned connection,
            // never a connection object that the application can immediately reuse.
            var opening = Task.Run(() => db.Database.OpenConnectionAsync(cancellationToken), cancellationToken);
            if (await Task.WhenAny(opening, _openingCancelled.Task) != opening)
            {
                // A provider can register a throwing callback while unwinding a cancelled open.
                // Observe that failure on caller cancellation, without waiting for a busy pool
                // or extending the transaction deadline. No transaction has started yet.
                if (cancellationToken.IsCancellationRequested && !opening.IsCompleted)
                    await Task.WhenAny(opening, Task.Delay(TimeSpan.FromMilliseconds(100), _deadline.Token));
                if (!opening.IsCompleted)
                {
                    _pendingOpen = opening;
                    throw new OperationCanceledException("The call ended while waiting for a MySQL connection.");
                }
            }
            await opening;
        }
        else await db.Database.OpenConnectionAsync(cancellationToken);
        bool ended;
        lock (_sync)
        {
            ended = _aborted;
            if (!ended) _target = (connection.ServerThread, settings.ConnectionString);
        }
        if (ended)
        {
            if (!ownPool) await MySqlSessionLimits.CloseAsync(db);
            throw new OperationCanceledException("The call ended while its connection was opening.");
        }
        var cover = new Cover(this, db);
        try { if (!ownPool) cover.Limits = await MySqlSessionLimits.SaveAsync(db, cancellationToken); }
        catch
        {
            await cover.DisposeAsync();
            throw;
        }
        return cover;
    }

    /// <summary>
    /// The server's half, for a process that is frozen or cut off and cannot send the KILL: the server ends a session that
    /// has idled this long, and rolls its transaction back. Set it before the transaction's first lock. It runs only between
    /// statements, where an owner that idles for a lease has lost the partition anyway. In whole seconds, as MySQL has it.
    /// It stays on the session in the store's own pool (<see cref="MySqlSessionLimits"/>): the pool pings a connection before it
    /// hands it out, and replaces one the server closed.
    /// </summary>
    internal static string IdleLimit(TimeSpan lease) =>
        FormattableString.Invariant($"SESSION wait_timeout = {(long)Math.Clamp(Math.Ceiling(lease.TotalSeconds), 1, 28800)}");

    /// <summary>
    /// The last step before COMMIT is sent. False when the session is already being ended: the caller must not send it.
    /// COMMIT then has a budget of its own, because ending it makes the outcome unknown.
    /// </summary>
    internal bool TryCommit(TimeSpan budget)
    {
        lock (_sync)
        {
            if (_aborted) return false;
            _commitSent = true;
        }
        Arm(budget);
        return true;
    }

    /// <summary>Ends the session at this earlier deadline as well, until the result is disposed.</summary>
    internal IDisposable On(CancellationToken deadline) => deadline.Register(Abort);

    private void Arm(TimeSpan budget)
    {
        if (budget == Timeout.InfiniteTimeSpan) return;     // the caller's token is the only bound
        _deadline.CancelAfter(budget < TimeSpan.Zero ? TimeSpan.Zero : budget > Longest ? Longest : budget);
    }

    private void Abort()
    {
        lock (_sync)
        {
            _aborted = true;
            _openingCancelled.TrySetResult();
            // The synchronous driver paths do honour their timeouts, so each attempt is bounded.
            if (_target is { } target) _killing ??= Task.Run(() => KillAsync(target.Session, target.Connection));
        }
    }

    private async Task KillAsync(int session, string connectionString)
    {
        while (true)
        {
            try
            {
                using var connection = new MySqlConnection(connectionString);
                connection.Open();
                using var command = new MySqlCommand(FormattableString.Invariant($"KILL CONNECTION {session}"), connection);
                command.ExecuteNonQuery();
                return;
            }
            catch (MySqlException error) when (error.Number == (int)MySqlErrorCode.NoSuchThread) { return; }
            catch (Exception) { }       // an unreachable or full server: try again while the call is still in flight
            await Task.Delay(TimeSpan.FromSeconds(1));
            lock (_sync) if (_target is null) return;
        }
    }

    public void Dispose()
    {
        _onCaller.Dispose();
        _onDeadline.Dispose();
        _deadline.Dispose();
    }

    private sealed class Cover(MySqlSessionAbort owner, EngineDb db) : IAsyncDisposable
    {
        internal MySqlSessionLimits? Limits { get; set; }

        public async ValueTask DisposeAsync()
        {
            Task? killing;
            lock (owner._sync) (owner._target, killing) = (null, owner._killing);
            if (killing is not null) await killing;
            // Restoration can have to discard a live connection. Retire the target and join a pending
            // cancellation first so neither the host nor the pool can receive a session still being ended.
            if (Limits is not null)
            {
                await Limits.DisposeAsync();
                await MySqlSessionLimits.CloseAsync(db);
            }
        }
    }
}
