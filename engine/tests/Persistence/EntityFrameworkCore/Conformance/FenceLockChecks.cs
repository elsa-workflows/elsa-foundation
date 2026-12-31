using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>A commit over several partitions checks and locks one fence row for each: a stale one refuses it whole, and two commits that overlap queue.</summary>
internal static class FenceLockChecks
{
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);

    /// <summary>Commits to 1, 3 and 8 partitions at a time, then to 8 with one stale fence: refused whole, and no position moved.</summary>
    internal static async Task RunFenceAsync(EfDatabase database, int partitions)
    {
        var store = database.Core;
        var fences = (await store.TakeAsync([.. Enumerable.Range(0, partitions)], "fence", Lease)).Taken.ToArray();
        foreach (var count in new[] { 1, 3, partitions })
        {
            var landed = (await store.CommitAsync(Flush(fences.Take(count), "k" + count))).Landed;
            for (var partition = 0; partition < count; partition++) fences[partition] = fences[partition] with { Position = fences[partition].Position + 1 };
            Check.That(landed && await PositionsAsync(database) == string.Join(" ", fences.Select(fence => fence.Position)), $"a commit to {count} partitions moves the position of each by one");
        }
        await store.ReleaseAsync(5, fences[5].Epoch);
        await store.TakeAsync(5, "other", Lease);
        var before = await PositionsAsync(database);
        Check.That(!(await store.CommitAsync(Flush(fences, "stale"))).Landed && await PositionsAsync(database) == before,
            $"one stale fence of {partitions} refuses the whole commit and moves no position");
    }

    /// <summary>
    /// One owner holds partitions 1, 2 and 3. Commit X lists its fences 1, 2, 3 and commit Y lists them 3, 2, 1. An outside transaction holds
    /// row 2 until both wait. Locked in ascending order, Y queues behind X: X lands, and Y is refused by its stale fence. With
    /// <paramref name="broken"/> the store locks in the order of the commit (<see cref="EfStore.UnorderedFenceLocks"/>), so the two must deadlock.
    /// </summary>
    internal static async Task RunLockOrderAsync(EfDatabase database, bool broken)
    {
        var store = StoreFixture.Create(database.CreateWorker(), unorderedFenceLocks: broken);
        var held = (await store.TakeAsync([1, 2, 3], "order", Lease)).Taken;
        var deadlocks = await database.Sessions.CountDeadlocksAsync();
        await using var hold = await database.HoldPartitionAsync(2);
        var x = CommitAsync(held, "x");
        var waited = await database.Sessions.WaitAsync(1);
        var y = CommitAsync(held.Reverse(), "y");
        waited &= await database.Sessions.WaitAsync(2);
        await hold!.DisposeAsync();
        var answers = await Task.WhenAll(x, y).WaitAsync(TimeSpan.FromSeconds(60));
        var counted = await database.Sessions.CountDeadlocksAsync() - deadlocks;
        var positions = await PositionsAsync(database);
        Console.WriteLine($"commits: {string.Join(", ", answers)}; deadlocks {counted}, answered as a stale fence {StoreFixture.FenceViolations(store)}; positions {positions}");
        Check.That(waited, "both commits waited before the row was released");
        // PostgreSQL's counter lags behind the deadlock; the store's own answer does not.
        var deadlocked = counted > 0 || StoreFixture.FenceViolations(store) > 0 || answers.Any(answer => answer.Contains(database.Sessions.Deadlock, StringComparison.Ordinal));
        if (broken) Check.That(deadlocked, "commits that lock in their own order deadlock");
        else Check.That(!deadlocked && answers is ["landed", "refused"] or ["refused", "landed"] && positions == "0 1 1 1 0 0 0 0", "one commit lands, the other is refused, and nothing deadlocks");

        async Task<string> CommitAsync(IEnumerable<PartitionFence> fences, string name)
        {
            try { return (await Task.Run(async () => await store.CommitAsync(Flush(fences, name)))).Landed ? "landed" : "refused"; }
            catch (StoreException error) { return DatabaseSessions.Describe(error); }
        }
    }

    private static CommitBatch Flush(IEnumerable<PartitionFence> fences, string name)
    {
        PartitionFence[] listed = [.. fences];
        return CommitBatch.Owned(listed, Lease, false, [.. listed.Select(fence => Make.New($"{fence.Partition}/{name}"))], [], []);
    }

    private static async Task<string> PositionsAsync(EfDatabase database)
    {
        await using var db = database.CreateContext();
        return string.Join(" ", await db.Partitions.AsNoTracking().OrderBy(row => row.Id).Select(row => row.Position).ToListAsync());
    }
}
