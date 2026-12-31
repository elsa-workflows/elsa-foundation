using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>
/// Takes, heartbeats and a commit that overlap never wait for each other in a circle. An outside transaction holds the rows that force an
/// interleaving, and lets go once the database reports that the sessions wait.
/// </summary>
internal static class NodeLeaseDeadlockChecks
{
    private static readonly TimeSpan Brief = TimeSpan.FromSeconds(1), Lease = TimeSpan.FromSeconds(60), Window = TimeSpan.FromSeconds(3);
    private const string HoldFirstPartition = """UPDATE "elsa_engine_partition" SET "Died" = "Died" WHERE "Id" = 0""";

    /// <summary>
    /// Nodes a and b each take over the other's partitions, while both of their records are held.
    /// With <paramref name="broken"/> each take holds the other's record that it read, and then waits to write its own.
    /// </summary>
    internal static async Task RunMutualTakesAsync(EfDatabase database, bool broken)
    {
        var levels = new TransactionLevels();
        var store = StoreFixture.Create(database.CreateWorker(levels), holdsNodeRead: broken);
        await SeedJournalAsync(database.Core);
        var (a, b) = (await TakeAsync(store, "a", [1, 2]), await TakeAsync(store, "b", [3, 4]));
        await ExpireAsync();
        var deadlocks = await database.Sessions.CountDeadlocksAsync();
        levels.Seen.Clear();

        await using var hold = await database.Sessions.HoldAsync("""UPDATE "elsa_engine_node" SET "SeenAt" = "SeenAt" + 1 WHERE "Id" IN ('a', 'b')""");
        var takes = new Calls();
        var takenByA = takes.Send("a takes 3 and 4", () => store.TakeAsync([3, 4], "a", Lease));
        var waited = await database.Sessions.WaitAsync(1);
        var takenByB = takes.Send("b takes 1 and 2", () => store.TakeAsync([1, 2], "b", Lease));
        waited &= await database.Sessions.WaitAsync(2);
        await hold.DisposeAsync();
        await takes.EndAsync();

        Check.That(waited, "both takes waited before the rows were released");
        var deadlocked = takes.Failed(database.Sessions.Deadlock) || await database.Sessions.CountDeadlocksAsync() > deadlocks;
        if (broken)
        {
            Check.That(deadlocked, "the broken takes deadlock");
            return;
        }
        Check.That(!deadlocked && !takes.Failed(), "nothing deadlocked or failed");
        Check.That(Next(b).SequenceEqual((await takenByA)!.Taken) && Next(a).SequenceEqual((await takenByB)!.Taken),
            "each node has the other's partitions, at the next epoch and the same position");
        Check.That(levels.Seen.Count >= 2 && levels.Seen.All(level => level == IsolationLevel.ReadCommitted), "the takes ran at READ COMMITTED");

        static IEnumerable<PartitionFence> Next(IEnumerable<PartitionFence> held) => held.Select(fence => fence with { Epoch = fence.Epoch + 1 });
    }

    /// <summary>The expired nodes p and r both send a heartbeat while a partition row is held.</summary>
    internal static async Task RunHeartbeatsAsync(EfDatabase database)
    {
        var store = database.Core;
        await TakeAsync(store, "r", [1]);
        await TakeAsync(store, "p", [2, 3]);
        await RunAsync(database, async calls =>
        {
            calls.Send("p's heartbeat", () => store.NodeHeartbeatAsync("p", Lease, Window));
            await database.Sessions.WaitAsync(1);
            calls.Send("r's heartbeat", () => store.NodeHeartbeatAsync("r", Lease, Window));
            await database.Sessions.WaitAsync(2);
        });
    }

    // A renewal after the plain read is too late. A change of owner before the lock must still win.
    private static async Task CheckTakeAfterReadAsync(EfDatabase database)
    {
        var original = await TakeAsync(database.Core, "original", [6, 7]);
        await ExpireAsync();
        var race = new BeforeContenderBeat(async token =>
        {
            var moved = await database.Core.TakeAsync([6], "winner", Lease, token);
            Check.That(moved.Taken is [{ Partition: 6 }], "the winner takes 6 before the contender locks it");
            var beat = await database.Core.NodeHeartbeatAsync("original", Lease, Window, token);
            Check.That(beat.Owned is [{ Partition: 7 }], "the original owner renews 7 after the contender read its expired lease");
        });
        var contender = StoreFixture.Create(database.CreateWorker(race));
        var result = await contender.TakeAsync([6, 7], "contender", Lease);
        Check.That(result.Taken is [{ Partition: 7 } next] && next.Epoch == original.Single(f => f.Partition == 7).Epoch + 1,
            "the contender keeps its expiry decision only for the partition whose owner did not change");
        Check.That((await database.Core.NodeHeartbeatAsync("winner", Lease, Window)).Owned is [{ Partition: 6 }],
            "the contender left the winner's partition alone");
    }

    private sealed class BeforeContenderBeat(Func<CancellationToken, Task> intervene) : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            var sql = command.CommandText;
            // The take writes its own node after reading the owners and before locking the partitions.
            if (sql.Contains("elsa_engine_node", StringComparison.Ordinal) && sql.Contains("INSERT", StringComparison.Ordinal))
                await intervene(cancellationToken);
            return result;
        }
    }

    /// <summary>The expired node p sends a heartbeat, a commit and a take, while q takes one of its partitions.</summary>
    internal static async Task RunHeartbeatAndTakesAsync(EfDatabase database)
    {
        await CheckTakeAfterReadAsync(database);
        var store = database.Core;
        await TakeAsync(store, "r", [1]);
        var held = await TakeAsync(store, "p", [2, 3]);
        await RunAsync(database, async calls =>
        {
            calls.Send("p's heartbeat", () => store.NodeHeartbeatAsync("p", Lease, Window));
            await database.Sessions.WaitAsync(1);
            calls.Send("q takes 1 and 2", () => store.TakeAsync([1, 2], "q", Lease));
            await database.Sessions.WaitAsync(2);
        }, calls =>
        {
            calls.Send("p's commit to 3", () => store.CommitAsync(CommitBatch.Owned([held[1]], Lease, false, [Make.New("3/p")], [], [])));
            calls.Send("p takes 5", () => store.TakeAsync([5], "p", Lease));
        });
    }

    // Where reads take no locks the heartbeats do not wait for the held row. The calls then overlap without a forced order.
    private static async Task RunAsync(EfDatabase database, Func<Calls, Task> whileHeld, Action<Calls>? afterwards = null)
    {
        await ExpireAsync();
        var deadlocks = await database.Sessions.CountDeadlocksAsync();
        var calls = new Calls();
        await using (await database.Sessions.HoldAsync(HoldFirstPartition)) await whileHeld(calls);
        afterwards?.Invoke(calls);
        await calls.EndAsync();
        Check.That(!calls.Failed() && await database.Sessions.CountDeadlocksAsync() == deadlocks, "nothing deadlocked or failed");
    }

    private static async Task<IReadOnlyList<PartitionFence>> TakeAsync(IWorkerStore store, string node, int[] partitions)
    {
        var taken = (await store.TakeAsync(partitions, node, Brief)).Taken;
        return taken.Count == partitions.Length ? taken : throw new InvalidOperationException($"{node} could not take its partitions.");
    }

    private static Task ExpireAsync() => Task.Delay(Brief + TimeSpan.FromMilliseconds(500));

    // Gives each partition a position of its own, so that a take that mixes them up shows.
    private static async Task SeedJournalAsync(IWorkerStore store)
    {
        var seed = await store.TakeAsync([1, 2, 3, 4], "seed", Lease);
        var turns = seed.Taken.SelectMany(fence => Enumerable.Range(0, fence.Partition).Select(row => Make.New($"{fence.Partition}/seed-{row}"))).ToArray();
        if (!(await store.CommitAsync(CommitBatch.Owned(seed.Taken, Lease, false, turns, [], []))).Landed) throw new InvalidOperationException("The seed did not land.");
        await store.ReleaseAsync(seed.Taken);
    }

    private sealed class Calls
    {
        private readonly List<Task> _running = [];
        private readonly ConcurrentQueue<string> _failures = new();

        public Task<T?> Send<T>(string what, Func<ValueTask<T>> call) where T : class
        {
            var running = Task.Run(async () =>
            {
                try { return await call(); }
                catch (StoreException error)
                {
                    _failures.Enqueue(DatabaseSessions.Describe(error));
                    Console.WriteLine($"{what} failed: {DatabaseSessions.Describe(error)}");
                    return null;
                }
            });
            _running.Add(running);
            return running;
        }

        public Task EndAsync() => Task.WhenAll(_running).WaitAsync(TimeSpan.FromSeconds(90));

        public bool Failed(string code = "") => _failures.Any(failure => failure.Contains(code, StringComparison.Ordinal));
    }

    private sealed class TransactionLevels : DbTransactionInterceptor
    {
        internal ConcurrentQueue<IsolationLevel> Seen { get; } = new();

        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData,
            DbTransaction result, CancellationToken cancellationToken = default)
        {
            Seen.Enqueue(result.IsolationLevel);
            return new(result);
        }
    }
}
