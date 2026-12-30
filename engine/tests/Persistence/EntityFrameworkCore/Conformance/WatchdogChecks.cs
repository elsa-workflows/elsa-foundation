using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>
/// The watchdog ends a commit that a lock or a pause holds up, and the next owner then commits the same work once. On PostgreSQL the check also
/// shows what a host that disappears leaves behind, with and without <c>client_connection_check_interval</c>.
/// </summary>
internal static class WatchdogChecks
{
    private const string Actor = "0/watchdog";
    private const string OldOwner = "watchdog-old";
    private const string ChildConnection = "ENGINE_WATCHDOG_CONNECTION";
    private const string BlockedCommit = "blocked-commit", OwnerExit = "owner-exit", OwnerExitUnnoticed = "owner-exit-unnoticed";
    private const int LeftBehind = 71;
    private static readonly TimeSpan LeaseTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ProcessExitBudget = TimeSpan.FromSeconds(3);

    /// <summary>The commit waits for the partition's row, which another transaction holds.</summary>
    internal static async Task RunBlockedCommitAsync(string engine, EfDatabase database)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        var first = await TakeFirstAsync(database, token);
        string result;
        await using (await database.HoldPartitionAsync(0))
        {
            // Connector/NET can block the thread that cancels, so MySQL's commit runs in a process that can be ended.
            result = engine == "mysql"
                ? await EndInOtherProcessAsync(engine, database, first, token)
                : await EndAsync(database.Core, first, blocked => WaitForLockAsync(database, blocked), token);
        }
        await VerifySuccessorAsync(database, first, token);
        Console.WriteLine($"{engine}: the watchdog {result} a commit that waited for a lock");
    }

    /// <summary>The commit holds the partition's row and waits before its COMMIT. PostgreSQL only.</summary>
    internal static async Task RunHeldFenceAsync(EfDatabase database)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        var first = await TakeFirstAsync(database, token);
        await using (var blocker = database.CreateContext())
        {
            await using var hold = await blocker.Database.BeginTransactionAsync(token);
            var blockerPid = await HoldPostgresBlockerAsync(blocker, token);
            var pause = new PauseBeforeCommit();
            var result = await EndAsync(StoreFixture.Create(database.CreateWorker(pause)), first, blocked => WaitForPostgresFenceAsync(database, blockerPid, () => blocked.IsCompleted, token), token);
            Check.That(pause.ObservedCancellation, "the waiting PostgreSQL command reported the watchdog's cancellation");
            Check.That(await FenceCanBeLockedAsync(database, token), "the worker's fence lock cleared after cancellation");
            await RequirePostgresBlockerAsync(blocker, blockerPid, token);
            Console.WriteLine($"postgres: the watchdog {result} a commit that held its fence");
        }
        await VerifySuccessorAsync(database, first, token);
    }

    /// <summary>
    /// The process of the owner ends while its commit holds the partition's row and waits. PostgreSQL only: it frees the row when
    /// <paramref name="noticed"/>, that is when the session checks for a lost connection, and otherwise keeps it past the lease.
    /// </summary>
    internal static async Task RunOwnerExitAsync(EfDatabase database, bool noticed)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = limit.Token;
        var first = await TakeFirstAsync(database, token);
        await CheckOwnerExitAsync(database, first, noticed, token);
        await VerifySuccessorAsync(database, first, token);
    }

    private static async Task<Lease> TakeFirstAsync(EfDatabase database, CancellationToken token) =>
        await database.Core.TakeAsync(0, OldOwner, LeaseTime, token) ?? throw new InvalidOperationException("The old owner did not take the partition.");

    // Commits under a watchdog whose clock the check moves, once the commit is stuck.
    private static async Task<string> EndAsync(IWorkerStore store, Lease first, Func<Task, Task> untilStuck, CancellationToken token)
    {
        long monotonic = 0;
        var ended = new List<string>();
        var watchdog = new WatchdogProbe(LeaseTime, ended.Add, () => monotonic);
        var commit = watchdog.Watch(store).CommitAsync(Flush(first), token).AsTask();
        await untilStuck(commit);
        Check.That(!commit.IsCompleted && watchdog.Check() == 0, "the commit is stuck before the watchdog's deadline");
        monotonic = (long)(LeaseTime.TotalMilliseconds * 2);
        Check.That(watchdog.Check() == 1, "the watchdog cancels the commit");
        var result = await AwaitInterruptedAsync(commit, LeaseTime / 3, token);
        monotonic += (long)(LeaseTime.TotalMilliseconds / 3);
        Check.That(watchdog.Check() == 0 && watchdog.Closed == 1 && ended.Count == 0, "the commit ended before the watchdog left it behind");
        return result;
    }

    private static async Task WaitForLockAsync(EfDatabase database, Task blocked) =>
        Check.That(await database.Sessions.WaitAsync(1, blocked), "the database reports that the commit waits for a lock");

    private static async Task CheckOwnerExitAsync(EfDatabase database, Lease first, bool noticed, CancellationToken token)
    {
        await using var blocker = database.CreateContext();
        await using var hold = await blocker.Database.BeginTransactionAsync(token);
        var blockerPid = await HoldPostgresBlockerAsync(blocker, token);
        using var child = StartWorker("postgresql", noticed ? OwnerExit : OwnerExitUnnoticed, database, first);
        try
        {
            await WaitForPostgresFenceAsync(database, blockerPid, () => child.HasExited, token);
            Check.That(!child.HasExited, "the isolated owner is still running with an open transaction");
            var elapsed = Stopwatch.StartNew();
            child.Kill();
            await child.WaitForExitAsync(token);
            Check.That(child.ExitCode != 0, "the isolated owner process exited abruptly");

            if (noticed)
            {
                using var clearance = CancellationTokenSource.CreateLinkedTokenSource(token);
                clearance.CancelAfter(ProcessExitBudget);
                while (!await FenceCanBeLockedAsync(database, clearance.Token))
                    await Task.Delay(25, clearance.Token);
                elapsed.Stop();
                await RequirePostgresBlockerAsync(blocker, blockerPid, token);
                Check.That(elapsed.Elapsed <= ProcessExitBudget,
                    $"PostgreSQL released the fence {elapsed.ElapsedMilliseconds} ms after the exit signal while the advisory blocker remained");
            }
            else
            {
                // Give the disconnected session the entire positive budget. The lease expires sooner.
                await Task.Delay(ProcessExitBudget, token);
                await using var observer = database.CreateContext();
                Check.That(await observer.Database.SqlQuery<bool>($"""
                    SELECT EXISTS (
                        SELECT 1 FROM "elsa_engine_partition" p JOIN "elsa_engine_node" n ON n."Id" = p."Owner"
                        WHERE p."Id" = 0 AND p."Epoch" = {first.Epoch} AND p."Owner" = {OldOwner}
                            AND n."LeaseUntil" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                    ) AS "Value"
                    """).SingleAsync(token), "the database clock is past the original owner's persisted lease");
                Check.That(!await FenceCanBeLockedAsync(database, token),
                    "without disconnect detection the exited owner's transaction still holds the fence past lease expiry");
                await RequirePostgresBlockerAsync(blocker, blockerPid, token);
            }
        }
        finally
        {
            await KillAsync(child);
        }
    }

    private static async Task<int> HoldPostgresBlockerAsync(DbContext blocker, CancellationToken token)
    {
        await blocker.Database.ExecuteSqlRawAsync("SET LOCAL idle_in_transaction_session_timeout = 0", token);
        if (blocker.Database.GetDbConnection() is NpgsqlConnection { PostgreSqlVersion.Major: >= 17 })
            await blocker.Database.ExecuteSqlRawAsync("SET LOCAL transaction_timeout = 0", token);
        var pid = await blocker.Database.SqlQueryRaw<int>("""SELECT pg_backend_pid() AS "Value" """).SingleAsync(token);
        await blocker.Database.ExecuteSqlRawAsync(AwaitAdvisoryLock, token);
        return pid;
    }

    private static async Task RequirePostgresBlockerAsync(DbContext blocker, int pid, CancellationToken token) =>
        Check.That(await blocker.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_locks WHERE pid = {pid} AND pid = pg_backend_pid() AND locktype = 'advisory'
                    AND classid = 4229 AND objid = 5 AND objsubid = 2 AND granted
            ) AS "Value"
            """).SingleAsync(token), "the original advisory lock is still held by the blocking transaction");

    private static async Task WaitForPostgresFenceAsync(EfDatabase database, int blockerPid, Func<bool> ended, CancellationToken token)
    {
        await using var observer = database.CreateContext();
        while (!await observer.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT 1 FROM pg_stat_activity activity
                WHERE activity.datname = current_database() AND activity.application_name = 'engine-worker'
                    AND {blockerPid} = ANY(pg_blocking_pids(activity.pid))
            ) AS "Value"
            """).SingleAsync(token))
        {
            if (ended())
                throw new InvalidOperationException("The owner stopped before its session reached the advisory lock.");
            await Task.Delay(25, token);
        }
        Check.That(!await FenceCanBeLockedAsync(database, token), "the waiting worker owns the physical partition row lock");
    }

    private const string AwaitAdvisoryLock = "SELECT pg_advisory_xact_lock(4229, 5)";

    private sealed class PauseBeforeCommit(bool? noticesDisconnect = null) : DbTransactionInterceptor
    {
        public bool ObservedCancellation { get; private set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandTimeout = 0;
            command.CommandText = "SET LOCAL statement_timeout = 0; SET LOCAL lock_timeout = 0";
            await command.ExecuteNonQueryAsync(cancellationToken);
            if (noticesDisconnect is not null)
            {
                if (command.Connection is NpgsqlConnection { PostgreSqlVersion.Major: >= 17 })
                {
                    command.CommandText = "SET LOCAL transaction_timeout = 0";
                    await command.ExecuteNonQueryAsync(cancellationToken);
                }
                command.CommandText = noticesDisconnect.Value
                    ? "SET LOCAL client_connection_check_interval = '100ms'"
                    : "SET LOCAL client_connection_check_interval = 0";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            command.CommandText = AwaitAdvisoryLock;
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (Exception error) when (cancellationToken.IsCancellationRequested &&
                error is OperationCanceledException or PostgresException { SqlState: PostgresErrorCodes.QueryCanceled })
            {
                ObservedCancellation = true;
                throw;
            }
            throw new InvalidOperationException("The advisory lock was released before the worker command was cancelled.");
        }
    }

    private static async Task<bool> FenceCanBeLockedAsync(EfDatabase database, CancellationToken token)
    {
        await using var db = database.CreateContext();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        try
        {
            await db.Database.ExecuteSqlRawAsync("""SELECT 1 FROM "elsa_engine_partition" WHERE "Id" = 0 FOR UPDATE NOWAIT""", token);
            return true;
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return false;
        }
    }

    private static async Task VerifySuccessorAsync(EfDatabase database, Lease first, CancellationToken token)
    {
        var store = database.Store;
        var before = await store.ReadJournalAsync(0, 0, 10, token);
        Check.That(before.Count == 0 && (await store.LoadAsync([Actor], token)).Count == 0,
            "The interrupted transaction left no checkpoint or journal row.");

        Lease? second;
        while ((second = await store.TakeAsync(0, "watchdog-successor", LeaseTime, token)) is null)
            await Task.Delay(25, token);
        Check.That(second.Epoch > first.Epoch && second.Position == first.Position,
            "The successor took a later epoch at the unchanged journal position.");
        Check.That((await store.CommitAsync(Flush(second), token)).Landed, "The successor committed the same work.");
        var after = await store.ReadJournalAsync(0, 0, 10, token);
        Check.That(after is [{ Instance: Actor, Revision: 1, Position: 1 }] &&
            (await store.LoadAsync([Actor], token)) is [{ Revision: 1 }], "Only the successor's checkpoint and journal row are stored.");
    }

    private static async Task<string> EndInOtherProcessAsync(string engine, EfDatabase database, Lease lease, CancellationToken token)
    {
        using var child = StartWorker(engine, BlockedCommit, database, lease);
        try
        {
            await WaitForLockAsync(database, child.WaitForExitAsync(token));
            await child.StandardInput.WriteLineAsync("cancel".AsMemory(), token);
            child.StandardInput.Close();
            await child.WaitForExitAsync(token);
            Check.That(child.ExitCode is 0 or LeftBehind, "the other process ended while the lock was still held");
            return child.ExitCode == LeftBehind ? "left behind" : "ended";
        }
        finally
        {
            await KillAsync(child);
        }
    }

    private static async Task KillAsync(Process child)
    {
        try { child.Kill(); }
        catch (InvalidOperationException) when (child.HasExited) { }
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
    }

    private static Process StartWorker(string engine, string stage, EfDatabase database, Lease lease)
    {
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardInput = true };
        string[] arguments = [typeof(WatchdogChecks).Assembly.Location, "watchdog-worker", engine, stage,
            lease.Epoch.ToString(CultureInfo.InvariantCulture), lease.Position.ToString(CultureInfo.InvariantCulture)];
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment[ChildConnection] = database.Worker;
        return Process.Start(start) ?? throw new InvalidOperationException("The other process did not start.");
    }

    /// <summary>The other process: it commits, and waits to be cancelled or killed.</summary>
    internal static async Task<int> RunWorkerAsync(string engine, string stage, long epoch, long position)
    {
        var connection = Environment.GetEnvironmentVariable(ChildConnection) ?? throw new InvalidOperationException("Only the watchdog check starts this process.");
        var provider = new EfProvider(engine, connection, []);
        var lease = new Lease(epoch, position, 0);
        if (stage is OwnerExit or OwnerExitUnnoticed)
        {
            await StoreFixture.Create(provider.Factory(connection, new PauseBeforeCommit(stage == OwnerExit))).CommitAsync(Flush(lease));
            throw new InvalidOperationException("The commit ended before the process was killed.");
        }

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = limit.Token;
        long monotonic = 0;
        var watchdog = new WatchdogProbe(LeaseTime, message =>
        {
            Console.WriteLine(message);
            Environment.Exit(1);
        }, () => monotonic);
        var commit = watchdog.Watch(StoreFixture.Create(provider.Factory(connection))).CommitAsync(Flush(lease), token).AsTask();
        if (await Console.In.ReadLineAsync(token) is not "cancel") return 2;
        Check.That(!commit.IsCompleted && watchdog.Check() == 0, "the commit is stuck before the watchdog's deadline");
        monotonic = (long)(LeaseTime.TotalMilliseconds * 2);
        Check.That(watchdog.Check() == 1, "the watchdog cancels the commit");
        try
        {
            await AwaitInterruptedAsync(commit, LeaseTime / 3, token);
            return 0;
        }
        catch (TimeoutException)
        {
            monotonic += (long)(LeaseTime.TotalMilliseconds / 3);
            watchdog.Check();
            await AwaitInterruptedAsync(commit, LeaseTime, token);
            return watchdog.LeftBehind == 1 ? LeftBehind : 0;
        }
    }

    private static CommitBatch Flush(Lease held) => new(0, held.Epoch, held.Position, LeaseTime, false, [Make.New(Actor)], [], []);

    private static async Task<string> AwaitInterruptedAsync(Task<Committed> commit, TimeSpan patience, CancellationToken token)
    {
        try
        {
            await commit.WaitAsync(patience, token);
            throw new InvalidOperationException("A current-fence commit returned without reporting an interruption.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return "cancelled"; }
        catch (StoreException error) when (error.Failure == Failure.Unknown)
        {
            Console.WriteLine($"interrupted: {DatabaseSessions.Describe(error)}");
            return "ended";
        }
    }
}
