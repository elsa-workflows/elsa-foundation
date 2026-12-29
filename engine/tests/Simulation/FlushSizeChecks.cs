namespace Elsa.Workflows.Engine.Simulation;

/// <summary>An owner on a slow database commits less at once, so that it does not lose its lease over the same work again and again.</summary>
internal static class FlushSizeChecks
{
    private const int Backlog = 2_000;    // More than one poll and one pass take.
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(10);

    internal static async Task Run(Action<bool, string> check)
    {
        await RunAsync(check, "slow turns", turnCost: 60, markCost: 1);
        await RunAsync(check, "slow marks", turnCost: 1, markCost: 60);
    }

    private static async Task RunAsync(Action<bool, string> check, string name, int turnCost, int markCost)
    {
        var time = 0L;
        var fast = false;
        var refuseNext = false;
        var inner = new InMemoryStore(1, () => time);
        var store = new DelayedCommit(inner) { BeforeCommit = Commit };
        await using var worker = new Worker("slow", 0, store, new WorkflowInstance([new Counter()]), new() { Lease = Lease, Monotonic = () => time });
        var host = new DurableHost([worker]);

        await StartAsync("slow");
        check(Cost(store.Batches.MaxBy(Cost)!) > Lease.TotalMilliseconds && Committed() == Backlog,
            $"{name}: an owner whose commit outlasts the lease gets through its work in smaller commits");
        var settled = store.Batches.Last(batch => batch.Turns.Count > 0);
        check(Cost(settled) <= Lease.TotalMilliseconds / 4, $"{name}: the commits end up well within the lease");

        fast = refuseNext = true;
        await StartAsync("fast");
        var turns = store.Batches.Select(batch => batch.Turns.Count).Where(count => count > 0).ToArray();
        check(!refuseNext && turns[1] <= turns[0], $"{name}: a commit that fails fast does not make the next one larger");
        check(turns.Max() > turns[0] * 4 && Committed() == Backlog * 2, $"{name}: the commits grow again when the database is fast");

        void Commit(CommitBatch batch)
        {
            if (fast)
            {
                if (!refuseNext || batch.Turns.Count == 0) return;
                refuseNext = false;
                throw new IOException("The database refused the connection.");
            }
            time += Cost(batch);
            if (Cost(batch) > Lease.TotalMilliseconds) throw new IOException("The commit outlasted the lease.");
        }

        int Cost(CommitBatch batch) => batch.Turns.Count * turnCost + batch.Seen.Count * markCost;

        int Committed() => inner.Instances.Values.Count(row => row.Revision == 1);

        async Task StartAsync(string prefix)
        {
            for (var number = 0; number < Backlog; number++)
                await inner.AddAsync(new($"{prefix}-{number}", InstanceRef.In(0, $"{prefix}-{number}"), "add", Json.Write(new Add(prefix)), Start: Counter.Spec));
            var expected = Committed() + Backlog;
            store.Batches.Clear();
            for (var pass = 0; pass < 500 && Committed() < expected; pass++)
            {
                if (await host.ActivateAsync(0) is not { } owner) continue;
                await owner.WokenAsync(null);
                await owner.RunAsync();
                if (worker.Instances.Any(instance => instance.Busy)) check(false, $"{name}: a pass runs no more turns than it can commit");
            }
        }
    }
}
