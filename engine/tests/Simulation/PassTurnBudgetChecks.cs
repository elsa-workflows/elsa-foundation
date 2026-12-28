namespace Elsa.Workflows.Engine.Simulation;

internal static class PassTurnBudgetChecks
{
    internal static async Task Run(Action<bool, string> check)
    {
        const long now = 1_701_700_000_000;
        var store = new InMemoryStore(1, () => now);
        var hot = InstanceRef.In(0, "a-hot");
        var first = InstanceRef.In(0, "z-first");
        var second = InstanceRef.In(0, "b-second");
        var turns = new List<InstanceRef>();
        var type = new WorkflowInstance([new Probe()]);
        var options = new WorkerOptions
        {
            PassTurnBudget = 1,
            Monotonic = () => 0,
            OnTurn = (actor, _, _) => turns.Add(actor)
        };
        var invalid = false;
        try { _ = new Worker("invalid", 0, store, type, options with { PassTurnBudget = 0 }); }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == nameof(WorkerOptions.PassTurnBudget)) { invalid = true; }
        check(invalid, "a pass turn budget must be positive");

        await store.AddAsync(new Message("hot", hot, "repeat", Json.Write(5), Start: Probe.Spec));
        await store.AddAsync(new Message("first", first, "note", Json.Write(10), Start: Probe.Spec));
        await store.AddAsync(new Message("second", second, "note", Json.Write(20), Start: Probe.Spec));
        await store.AddAsync(new Message("second-follow-up", second, "note", Json.Write(30)));

        await using var worker = new Worker("budget", 0, store, type, options);
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        var attempts = 0;
        var capped = true;
        while (turns.Count < 3 && attempts++ < 8)
        {
            var previous = turns.Count;
            await owner.WokenAsync(null);
            var delay = await owner.RunAsync();
            capped &= turns.Count - previous <= 1 && delay == TimeSpan.Zero;
        }
        check(capped && turns.Count == 3, "passes flush at most one turn and advise another pass while work remains");
        check(turns.SequenceEqual([hot, first, second]) &&
              store.Instances.ContainsKey(hot.Id) && store.Instances.ContainsKey(first.Id) &&
              store.Instances.TryGetValue(second.Id, out var checkpoint) &&
              Json.Read<List<int>>(checkpoint.State).SequenceEqual([20, 30]),
            "a continuously ready actor rotates behind waiting actors, and each actor keeps its input order");

        for (var i = 0; i < 20; i++)
        {
            await owner.WokenAsync(null);
            await owner.RunAsync();
        }
        check(store.Instances.TryGetValue(hot.Id, out var finished) &&
              Json.Read<List<int>>(finished.State).SequenceEqual([5, 4, 3, 2, 1]) &&
              store.Messages.Values.All(message => message.Done),
            "subsequent budgeted passes drain the productive actor without losing its turns");
        await SlowTurns(check);
        await SlowSingleCommits(check);
    }

    /// <summary>
    /// The host renews an owner's lease only while its passes complete within the lease. Thirty turns of a second each are three
    /// leases of work: in one pass they would be lost with the lease, and the next pass would begin the same thirty again.
    /// </summary>
    private static async Task SlowTurns(Action<bool, string> check)
    {
        const int actors = 30;
        var clock = 0L;
        var turns = 0;
        var store = new InMemoryStore(1, () => 1_701_700_000_000);
        var options = new WorkerOptions
        {
            Monotonic = () => clock,
            OnTurn = (_, _, _) =>
            {
                turns++;
                clock += 1_000;
            }
        };
        for (var actor = 0; actor < actors; actor++)
            await store.AddAsync(new Message("note-" + actor, InstanceRef.In(0, "timed-" + actor), "note", Json.Write(actor), Start: Probe.Spec));

        await using var worker = new Worker("timed", 0, store, new WorkflowInstance([new Probe()]), options);
        var host = new DurableHost([worker]);
        await using var owner = (await host.ActivateAsync(0))!;
        var longest = 0;
        var advised = true;
        for (var pass = 0; pass < actors && store.Instances.Count < actors; pass++)
        {
            await host.HeartbeatAsync(Defaults.Lease);
            var before = turns;
            await owner.WokenAsync(null);
            var delay = await owner.RunAsync();
            longest = Math.Max(longest, turns - before);
            advised &= delay == TimeSpan.Zero;
        }
        check(longest == 3 && advised,
            "a pass runs no further turn once its turns have taken a quarter of the lease, and advises another pass for those that are left");
        check(store.Instances.Count == actors && turns == actors,
            "so an owner whose ready turns take longer than its lease commits each of them once");
    }

    /// <summary>
    /// A batch that the store refuses is committed one turn at a time, to find the turn to set apart. With a store that takes a
    /// second for a commit, twelve such commits outlast the lease. The owner would lose it, and every turn not yet committed with it.
    /// </summary>
    private static async Task SlowSingleCommits(Action<bool, string> check)
    {
        // A quarter of the lease is 2.5 seconds, and the commit that is in flight when they are over lands at 3.
        const long share = 3_000;
        var first = await CommitRefusedBatch(refused: 0);
        var later = await CommitRefusedBatch(refused: 6);
        check(first.Longest == share && later.Longest == share && first.Turns == Actors && later.Turns == Actors,
            "a flush that commits a refused batch one turn at a time ends after a quarter of the lease, and no turn runs again");
        check(first.Settled && later.Settled && later.Left == Actors - 2,
            "the turns that are left are offered again by the next passes, also with the refused one among them, and it is set apart");

        // The lease guard expires at a clock read of the flush, and a message posted from inside that read finds the owner stood
        // down, as one from another thread would. The read that decides whether turns go back is the last of them today. Every
        // read is tried, so that the case still holds when the flush reads the clock in another place.
        var kept = 0;
        for (var at = 1; at <= later.FlushReads; at++)
        {
            var stoodDown = await CommitRefusedBatch(refused: 6, expiresAt: at);
            if (stoodDown.Left != 0 || !stoodDown.Settled) kept++;
        }
        check(kept == 0, "an owner that stood down beside those commits keeps none of their turns, and its next period of ownership commits them");
    }

    private const int Actors = 12;

    /// <param name="Longest">The milliseconds of the longest pass.</param>
    /// <param name="Turns">The turns that ran.</param>
    /// <param name="Left">The turns that waited for a commit after the first pass that left any, or after the pass in which the guard expired.</param>
    /// <param name="FlushReads">How often the owner had read the clock while it committed, up to the end of that pass.</param>
    /// <param name="Settled">Whether every turn was committed in the end, and only the refused one set apart.</param>
    private sealed record RefusedBatch(long Longest, int Turns, int Left, int FlushReads, bool Settled);

    private static async Task<RefusedBatch> CommitRefusedBatch(int refused, int? expiresAt = null)
    {
        var (clock, turns, flushReads, left, counting) = (0L, 0, 0, 0, true);
        Worker? worker = null;
        var store = new InMemoryStore(1, () => 1_701_700_000_000)
        {
            Refuses = row => row.State.Contains("99", StringComparison.Ordinal),
            Locking = _ => clock += 1_000
        };
        var options = new WorkerOptions
        {
            OnTurn = (_, _, _) => turns++,
            Monotonic = () =>
            {
                if (counting && worker is { Flushing: true } && ++flushReads == expiresAt)
                {
                    clock += (long)Defaults.Lease.TotalMilliseconds;
                    worker.Post(new Message("late", InstanceRef.In(0, "single-late"), "note", Json.Write(1), Start: Probe.Spec));
                }
                return clock;
            }
        };
        for (var actor = 0; actor < Actors; actor++)
            await store.AddAsync(new Message("note-" + actor, InstanceRef.In(0, "single-" + actor), "note", Json.Write(actor == refused ? 99 : actor), Start: Probe.Spec));

        await using var owned = worker = new Worker("single", 0, store, new WorkflowInstance([new Probe()]), options);
        var host = new DurableHost([worker]);
        await using var owner = (await host.ActivateAsync(0))!;
        var longest = 0L;
        for (var pass = 0; pass < 2 * Actors && store.Messages.Count > 0; pass++)
        {
            await host.HeartbeatAsync(Defaults.Lease);
            var before = clock;
            await owner.WokenAsync(null);
            await owner.RunAsync();
            if (counting && (worker.Queued > 0 || flushReads >= expiresAt))
                (left, counting) = (worker.Queued, false);
            longest = Math.Max(longest, clock - before);
        }
        var settled = store.Messages.Count == 0 && store.Instances.Values.Count(row => row.Status == InstanceStatus.Running) == Actors - 1 &&
            store.Instances.Values.Count(row => row.Status == InstanceStatus.Faulted) == 1;
        return new(longest, turns, left, flushReads, settled);
    }

    private sealed class Probe : Model<List<int>>
    {
        internal static readonly StartSpec Spec = new("pass-budget", "probe");
        public override string Key => Spec.Model;

        protected override void Turn(ITurn turn, List<int> state)
        {
            foreach (var input in turn.Inbox)
            {
                var value = input.Read<int>();
                state.Add(value);
                if (input.Kind == "repeat" && value > 1)
                    turn.Send(turn.Instance.Ref, "repeat", value - 1);
            }
        }
    }
}
