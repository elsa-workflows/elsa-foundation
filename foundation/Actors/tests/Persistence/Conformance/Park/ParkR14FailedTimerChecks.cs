using Elsa.Actors.Testing.InMemory;

namespace Elsa.Actors.Persistence.Conformance.Park;

// An actor whose timer failed a trial under an earlier owner also holds a job. Until that timer is settled, the next
// owner does not enter the job again.
internal static class ParkR14FailedTimerChecks
{
    private sealed class Probe : Elsa.Actors.Simulation.Model<List<string>>
    {
        public override string Key => "r14-failed-timer";
        public int Entries;
        protected override void Turn(ITurn turn, List<string> state)
        { foreach (var message in turn.Inbox) { if (message.Kind == "spawn") turn.StartJob("work"); else state.Add(message.Kind); } }
        public override ValueTask<object?> ExecuteJobAsync(SampleJob job, CancellationToken token)
        {
            Interlocked.Increment(ref Entries);
            var pending = new TaskCompletionSource<object?>(); token.Register(() => pending.TrySetCanceled(token)); return new(pending.Task);
        }
    }
    private static void Require(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    public static IEnumerable<(string Label, Func<Task> Run)> Cases()
    {
        foreach (var qualified in new[] { false, true })
        foreach (var exhausted in new[] { false, true })
        {
            foreach (var loaded in new[] { false, true })
                yield return ($"R14 failed timer read with the job {qualified}/{exhausted}/{loaded}", () => Run(qualified, exhausted, loaded, false));
            yield return ($"R14 failed timer with a job scheduler {qualified}/{exhausted}", () => Run(qualified, exhausted, true, true));
            yield return ($"R14 failed timer read while the job's callback waits {qualified}/{exhausted}", () => ReadWhileQueued(qualified, exhausted));
        }
    }
    private static async Task Run(bool qualified, bool exhausted, bool loaded, bool queued)
    {
        const string id = "0/actor";
        long time = 100;
        var store = new InMemoryStore(1, () => time); var model = new Probe(); var scheduler = new ParkR15Checks.Queue();
        async Task<Worker> Take(string name)
        {
            IActorType actor = new WorkflowInstance([model]);
            var owner = new Worker(name, 0, store, actor, new()
            {
                Monotonic = () => time, Horizon = TimeSpan.FromSeconds(40), TrialGroup = 1, MaxAttempts = exhausted ? 1 : 3,
                JobScheduler = queued && name == "third" ? scheduler : null
            });
            await new DurableHost([owner]).ActivateAsync(0); return owner;
        }
        async Task Drive(Worker owner, int count) { for (var i = 0; i < count; i++) { await owner.WokenAsync(null); await owner.RunAsync(); } }
        await using var first = await Take("first");
        await store.AddAsync(new("start", new(id), Kinds.Start, Start: new(model.Key, "definition", Creation: qualified ? new(1, 0, "first") : null)));
        await Drive(first, 5);
        await store.AddAsync(new("timer", new(id), "timer", Due: 5_000, TargetCreation: qualified ? 1 : null));
        await Drive(first, 2);
        Require(first.Post(new("spawn", new(id), "spawn", TargetCreation: qualified ? 1 : null)), "spawn post failed");
        await Drive(first, 4);
        Require(model.Entries == 1 && store.Messages["timer"].Seen == first.Epoch, "first real job/timer prefix was not established");
        time = 12_000;
        await using var second = await Take("second"); await Drive(second, 1);
        Require(store.Messages["timer"].Trial == second.Epoch, "the timer had no genuine failed trial");
        time = 24_000;
        await using var third = await Take("third");
        if (loaded)
        {
            Require(third.Post(new("future", new(id), "future", Due: 60_000, TargetCreation: qualified ? 1 : null)), "preload post failed");
            await third.LoadAsync();
        }
        await third.PollAsync();
        if (queued)
        {
            await third.FlushAsync();
            Require(scheduler.Pending.Count == 0, "the job of an actor with a failed timer trial was handed to the scheduler");
        }
        await third.LoadAsync();
        if (!queued) await third.FlushAsync();
        Require(model.Entries == 1 && store.Messages["timer"].Attempts == 1 && third.Owns && store.Ghost.Count == 0,
            "the failed timer admitted a new physical body");
        if (exhausted && !queued)
            Require(store.Messages[InboxKey.Ticket(id, "work", qualified ? 1 : 0)].Trial != third.Epoch,
                "the poison timer incorrectly fenced a fresh active sibling job");
    }

    // The route of ParkR15Checks: the third owner hands the job to its scheduler before it reads the failed timer. The
    // callback is held on its thread just before it enters, and the timer is read while it waits there.
    private static async Task ReadWhileQueued(bool qualified, bool exhausted)
    {
        const string id = "0/actor";
        long time = 100;
        var store = new InMemoryStore(1, () => time); var model = new Probe(); var scheduler = new ParkR15Checks.Queue();
        var readTimer = false;
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Worker> Take(string name)
        {
            IActorType actor = new WorkflowInstance([model]);
            if (name == "second") actor = new TrialWithdrawalAuthority(actor, ParkR15Checks.Guard);     // only the second owner may pass a job over
            var owner = new Worker(name, 0, store, actor, new()
            {
                Monotonic = () => time, Horizon = TimeSpan.FromSeconds(40), TrialGroup = 1, MaxAttempts = exhausted ? 1 : 3,
                PollLimit = name == "third" ? 1 : 500, JobScheduler = name == "third" ? scheduler : null,
                BeforeScheduledJobCheck = name == "third" ? () => { checking.TrySetResult(); release.Task.GetAwaiter().GetResult(); } : null,
                OnObservedDelivery = row => { if (name == "third" && row.Message.Id == "timer") readTimer = true; }
            });
            await new DurableHost([owner]).ActivateAsync(0); return owner;
        }
        async Task Drive(Worker owner, int count) { for (var i = 0; i < count; i++) { await owner.WokenAsync(null); await owner.RunAsync(); } }
        await using var first = await Take("first");
        await ParkR15Checks.AddGuard(first, store, model.Key);
        await store.AddAsync(new("start", new(id), Kinds.Start, Start: new(model.Key, "definition", Creation: qualified ? new(1, 0, "first") : null)));
        await Drive(first, 5);
        Require(first.Post(new("spawn", new(id), "spawn", TargetCreation: qualified ? 1 : null)), "spawn post failed");
        await Drive(first, 4);
        await store.AddAsync(new("timer", new(id), "timer", Due: 5_000, TargetCreation: qualified ? 1 : null));
        await Drive(first, 2);
        Require(model.Entries == 1 && store.Messages["timer"].Seen == first.Epoch, "first real job/timer prefix was not established");
        time = 12_000;
        await using var second = await Take("second"); await Drive(second, 1);
        Require(store.Messages["timer"].Trial == second.Epoch, "the timer had no genuine failed trial");
        time = 24_000;
        await using var third = await Take("third");
        Require(third.Post(new("future", new(id), "future", Due: 60_000, TargetCreation: qualified ? 1 : null)), "preload post failed");
        await ParkR15Checks.SettleGuard(third, store);
        await ParkR15Checks.Page(third);
        Require(scheduler.Pending.Count == 1 && !readTimer, "the job was not handed to the scheduler before the failed timer was read");
        var callback = Task.Run(scheduler.Drain); await checking.Task;
        try
        {
            await ParkR15Checks.Read(third);
            Require(readTimer, "the third owner did not read the failed timer while the job's callback waited");
            release.TrySetResult(); await callback;
            Require(model.Entries == (exhausted ? 1 : 2) && store.Messages["timer"].Attempts == 1 && third.Owns && store.Ghost.Count == 0,
                "a poison timer admitted a new physical body, or a healthy queued entry was lost");
        }
        finally { release.TrySetResult(); await callback; }
    }
}
