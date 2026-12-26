using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore;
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
    /// With <paramref name="broken"/> the take makes the mistake that deadlocks on this database.
    /// </summary>
    internal static async Task RunMutualTakesAsync(string engine, EfDatabase database, bool broken)
    {
        var levels = new TransactionLevels();
        var store = new EfStore(database.CreateWorker(levels))
        {
            RepeatableReadTake = broken && engine != "postgresql",
            NodeReadInUpdate = broken && engine == "mysql",
            LockNodeRead = broken && engine == "postgresql"
        };
        await SeedJournalAsync(database.Core);
        var (a, b) = (await TakeAsync(store, "a", [1, 2]), await TakeAsync(store, "b", [3, 4]));
        await ExpireAsync();
        var deadlocks = await database.Sessions.CountDeadlocksAsync();
        levels.Seen.Clear();

        // MySQL's broken take writes its own record before it reads the other's, so it has to be stopped at the partitions, after that write.
        await using var hold = await database.Sessions.HoldAsync(store.NodeReadInUpdate
            ? """UPDATE "elsa_engine_partition" SET "Died" = "Died" WHERE "Id" IN (1, 3)"""
            : """UPDATE "elsa_engine_node" SET "SeenAt" = "SeenAt" + 1 WHERE "Id" IN ('a', 'b')""");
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

    /// <summary>The expired node p sends a heartbeat, a commit and a take, while q takes one of its partitions.</summary>
    internal static async Task RunHeartbeatAndTakesAsync(EfDatabase database)
    {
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

    private static async Task<IReadOnlyList<PartitionFence>> TakeAsync(EfStore store, string node, int[] partitions)
    {
        var taken = (await store.TakeAsync(partitions, node, Brief)).Taken;
        return taken.Count == partitions.Length ? taken : throw new InvalidOperationException($"{node} could not take its partitions.");
    }

    private static Task ExpireAsync() => Task.Delay(Brief + TimeSpan.FromMilliseconds(500));

    // Gives each partition a position of its own, so that a take that mixes them up shows.
    private static async Task SeedJournalAsync(EfStore store)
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
