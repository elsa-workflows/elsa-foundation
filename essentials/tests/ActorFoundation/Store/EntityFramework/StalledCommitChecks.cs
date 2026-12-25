using System.Data.Common;
using System.Diagnostics;
using Kernel.EntityFramework;
using Kernel.Store.Conformance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Kernel.Ef.Conformance;

/// <summary>
/// #6509: a MySQL commit that stalls after its fence. Connector/NET neither ends an asynchronous read at its timeout nor
/// observes a cancelled token, so the store has to end the session, while this process stays alive, for a take to land.
/// </summary>
internal static class StalledCommitChecks
{
    private const string Actor = "0/stalled";
    private static readonly TimeSpan Steady = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan Slack = TimeSpan.FromSeconds(3);

    internal static async Task Run(Func<KernelDb> create, Func<IInterceptor, EfStore> withInterceptor, EfStore store, EfStore other)
    {
        await using (var admin = create())
            await admin.Database.ExecuteSqlRawAsync("SET GLOBAL innodb_lock_wait_timeout = 50");
        var held = await store.TakeAsync(0, "stalled", Steady) ?? throw new InvalidOperationException("The first take failed.");
        Require((await store.CommitAsync(Batch(held, 1, Steady))).Landed, "the first checkpoint landed");
        var (epoch, position) = (held.Epoch, held.Position + 1);

        // A row lock outlasting the lease, whole seconds and less than one.
        foreach (var lease in new[] { TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(500) })
            await OnBlockedRowAsync($"a {lease.TotalMilliseconds:F0} ms lease", async () =>
            {
                var call = store.CommitAsync(Batch(new(epoch, position, 0), 2, lease)).AsTask();
                Require(!(await call.WaitAsync(lease + Slack)).Landed, "the stalled commit answers not landed");
            });

        // The watchdog's close: the call's own token, long before its lease.
        await OnBlockedRowAsync("a cancelled call", async () =>
        {
            using var close = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var call = store.CommitAsync(Batch(new(epoch, position, 0), 2, Steady), close.Token).AsTask();
            try { await call.WaitAsync(Slack); }
            catch (StoreException error) when (error is { Failure: Failure.Unknown, InnerException: OperationCanceledException cancelled } && cancelled.CancellationToken == close.Token)
            {
                Console.WriteLine("ok the cancelled commit reports the caller's token");
                return;
            }
            throw new InvalidOperationException("A cancelled commit must report an unknown outcome with the caller's token.");
        });

        // COMMIT is sent and blocked: its outcome is unknown, never "not landed".
        var blockedAt = new BlockCommit(create);
        await using (blockedAt)
        {
            var call = withInterceptor(blockedAt).CommitAsync(Batch(new(epoch, position, 0), 2, TimeSpan.FromSeconds(1))).AsTask();
            try { await call.WaitAsync(TimeSpan.FromSeconds(2) + Slack); }
            catch (StoreException error) when (error.Failure == Failure.Unknown) { Console.WriteLine("ok a stalled COMMIT is unknown"); }
            Require(blockedAt.Blocked && call.IsFaulted, "the stalled COMMIT did not answer landed or not landed");
        }

        // The epoch moved with each take; the original owner cannot commit at the current position, and one successor can.
        Require(!(await store.CommitAsync(Batch(new(held.Epoch, position, 0), 2, Steady))).Landed, "the first owner's epoch is refused");
        Lease? last = null;
        for (var waited = Stopwatch.StartNew(); last is null && waited.Elapsed < Steady; await Task.Delay(100))
            last = await other.TakeAsync(0, "successor", Steady);       // refused until the first node's last lease has expired
        if (last is null) throw new InvalidOperationException("The successor could not take the partition.");
        Require(last.Position == position && (await other.CommitAsync(Batch(last, 2, Steady))).Landed, "the successor committed");
        var journal = await other.ReadJournalAsync(0, 0, 10);
        Require(journal.Select(row => (row.Position, row.Revision)).SequenceEqual([(1L, 1L), (2L, 2L)]) &&
            (await other.LoadAsync([Actor])) is [{ Revision: 2 }], "one successor revision and no missing or repeated journal row");

        async Task OnBlockedRowAsync(string what, Func<Task> commit)
        {
            await using var blocker = create();
            await using var hold = await blocker.Database.BeginTransactionAsync();
            await blocker.Database.ExecuteSqlRawAsync("SELECT 1 FROM elsa_engine_actor WHERE Id = {0} FOR UPDATE", Actor);
            await commit();
            // The row is still held; only the partition had to come free. The node's own lease is what bounds a real take.
            var watch = Stopwatch.StartNew();
            var taken = await store.TakeAsync(0, "stalled", TimeSpan.FromSeconds(5)).AsTask().WaitAsync(Slack);
            Require(taken is not null && taken.Epoch > epoch && taken.Position == position, $"{what}: the partition was taken in {watch.ElapsedMilliseconds} ms with the row still held");
            epoch = taken!.Epoch;
        }
    }

    /// <summary>The same stall in a take, a retake and a heartbeat, which hold the node's record and any partition they reached.</summary>
    internal static async Task RunTakes(Func<KernelDb> create, EfStore store)
    {
        await using (var admin = create())
            await admin.Database.ExecuteSqlRawAsync("SET GLOBAL innodb_lock_wait_timeout = 50");
        var held = await store.TakeAsync(0, "stalled", Steady) ?? throw new InvalidOperationException("The first take failed.");
        foreach (var lease in new[] { TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(500) })
        {
            // Two partitions: the take locks partition 0 and waits for partition 1.
            await StallsAsync($"take, {lease.TotalMilliseconds:F0} ms", "elsa_engine_partition", 1, Failure.Transient, lease, token => store.TakeAsync([0, 1], "stalled", lease, token).AsTask());
            await StallsAsync($"retake, {lease.TotalMilliseconds:F0} ms", "elsa_engine_partition", 0, Failure.Transient, lease, token => store.RetakeAsync(0, "stalled", held.Epoch, lease, token).AsTask());
            await StallsAsync($"heartbeat, {lease.TotalMilliseconds:F0} ms", "elsa_engine_node", "stalled", Failure.Unknown, lease / 3, token => store.NodeHeartbeatAsync("stalled", lease, lease, token).AsTask());
        }

        async Task StallsAsync(string what, string table, object key, Failure expected, TimeSpan bound, Func<CancellationToken, Task> call)
        {
            await using var blocker = create();
            await using var hold = await blocker.Database.BeginTransactionAsync();
            await blocker.Database.ExecuteSqlRawAsync($"SELECT 1 FROM {table} WHERE Id = {{0}} FOR UPDATE", key);
            try { await call(CancellationToken.None).WaitAsync(bound + Slack); throw new InvalidOperationException($"{what} answered over a held row."); }
            catch (StoreException error) when (error.Failure == expected) { Console.WriteLine($"ok {what}: {expected}"); }
            using var close = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            if (bound >= TimeSpan.FromSeconds(1))
                try { await call(close.Token).WaitAsync(Slack / 3); throw new InvalidOperationException($"{what} answered over a held row."); }
                catch (OperationCanceledException error) when (error.CancellationToken == close.Token) { Console.WriteLine($"ok {what}: cancelled"); }
            await using var left = create();
            for (var waited = Stopwatch.StartNew(); ; await Task.Delay(25))
            {
                var open = await left.Database.SqlQueryRaw<long>("SELECT COUNT(*) AS Value FROM information_schema.INNODB_TRX WHERE trx_mysql_thread_id NOT IN (CONNECTION_ID(), (SELECT PROCESSLIST_ID FROM performance_schema.threads WHERE PROCESSLIST_ID = {0}))",
                    ((MySql.Data.MySqlClient.MySqlConnection)blocker.Database.GetDbConnection()).ServerThread).SingleAsync();
                if (open == 0) break;
                if (waited.Elapsed > Slack) throw new InvalidOperationException($"{what} left a transaction open.");
            }
            Console.WriteLine($"ok {what}: no transaction left with the row still held");
        }
    }

    /// <summary>
    /// A dead link or a frozen process cannot send the KILL. The server ends the session itself once it has idled for the
    /// lease: every transaction that locks a partition, a node or a projection carries that limit before it commits.
    /// </summary>
    internal static async Task RunIdleLimit(Func<IInterceptor, EfStore> withInterceptor)
    {
        var limits = new ReadLimit();
        var store = withInterceptor(limits);
        Lease? held = null;
        foreach (var (lease, expected) in new[] { (TimeSpan.FromSeconds(7), 7L), (TimeSpan.FromMilliseconds(2500), 3L), (TimeSpan.FromMilliseconds(500), 1L) })
        {
            var what = $"{lease.TotalMilliseconds:F0} ms";
            await store.TakeAsync([0], "idle", lease);
            Expect($"take, {what}", expected);
            held = await store.RetakeAsync(0, "idle", held is null ? 1 : held.Epoch + 1, lease) ?? throw new InvalidOperationException("The retake failed.");
            Expect($"retake, {what}", expected);
            await store.NodeHeartbeatAsync("idle", lease, lease);
            Expect($"heartbeat, {what}", expected);
            Require((await store.CommitAsync(Batch(held, held.Position + 1, lease))).Landed, $"commit, {what}: landed");
            Expect($"commit, {what}", expected);
        }
        Require(await store.ProjectAsync(0, 0, 1, await store.ReadJournalAsync(0, 0, 1)), "the projection moved");
        Expect("projection", 10);

        // The last commit left a 1 s limit on its pooled session, which the server has closed by now.
        await Task.Delay(TimeSpan.FromSeconds(3));
        held = await store.TakeAsync(0, "idle", Steady) ?? throw new InvalidOperationException("The take after the idle time failed.");
        Require((await store.CommitAsync(Batch(held, held.Position + 1, Steady))).Landed, "a pooled session that the server closed while idle is replaced");

        void Expect(string what, long seconds)
        {
            Require(limits.Last == seconds, $"{what}: idle limit {limits.Last} s, expected {seconds}");
            limits.Last = null;
        }
    }

    private static CommitBatch Batch(Lease owned, long revision, TimeSpan lease) => new(0, owned.Epoch, owned.Position, lease, false,
        [Make.Turn(Actor, Make.Row(Actor, revision, "{}"), expected: revision == 1 ? null : revision - 1, journal: "[]")], [], []);

    private static void Require(bool condition, string expectation)
    {
        if (!condition) throw new InvalidOperationException(expectation);
        Console.WriteLine($"ok {expectation}");
    }

    /// <summary>Holds the server's global read lock from just before COMMIT, which waits for it without any row lock.</summary>
    private sealed class BlockCommit(Func<KernelDb> create) : DbTransactionInterceptor, IAsyncDisposable
    {
        private readonly KernelDb _db = create();
        internal bool Blocked { get; private set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            await _db.Database.OpenConnectionAsync(CancellationToken.None);
            await _db.Database.ExecuteSqlRawAsync("FLUSH TABLES WITH READ LOCK", CancellationToken.None);
            Blocked = true;
            return result;
        }

        public async ValueTask DisposeAsync()
        {
            if (Blocked) await _db.Database.ExecuteSqlRawAsync("UNLOCK TABLES");
            await _db.DisposeAsync();
        }
    }

    /// <summary>Reads the session's own idle limit on the transaction's connection, just before COMMIT.</summary>
    private sealed class ReadLimit : DbTransactionInterceptor
    {
        internal long? Last { get; set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            await using var command = transaction.Connection!.CreateCommand();
            (command.Transaction, command.CommandText) = (transaction, "SELECT @@SESSION.wait_timeout");
            Last = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
            return result;
        }
    }
}
