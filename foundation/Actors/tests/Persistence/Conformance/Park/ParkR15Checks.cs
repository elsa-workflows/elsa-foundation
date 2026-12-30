using Elsa.Actors.Testing.InMemory;

namespace Elsa.Actors.Persistence.Conformance.Park;

// Real store and trials: a control, or none, for an actor that holds a job and a timer that failed a trial under an earlier owner.
// In the fenced cases the next owner has fenced the job as its trial before it reads that timer: the job's ticket is the
// older message, the earlier owner passed it over because a terminate of another actor, the guard, was due
// (TrialWithdrawalAuthority), and the next owner reads one message per poll. It ends the guard before it reads the ticket.
internal static class ParkR15Checks
{
    internal const string Guard = "0/guard";

    internal sealed class Queue : TaskScheduler
    {
        public readonly List<Task> Pending = [];
        protected override void QueueTask(Task task) => Pending.Add(task);
        protected override bool TryExecuteTaskInline(Task task, bool queued) => false;
        protected override IEnumerable<Task> GetScheduledTasks() => Pending;
        public void Drain() { foreach (var task in Pending.ToArray()) { Pending.Remove(task); TryExecuteTask(task); } }
    }
    private sealed class Probe(bool holdBody) : Elsa.Actors.Simulation.Model<List<string>>
    {
        public override string Key => "r15";
        public int Entries;
        public TaskCompletionSource<object?>? Pending;
        protected override void Turn(ITurn turn, List<string> state)
        { foreach (var message in turn.Inbox) { if (message.Kind == "spawn") turn.StartJob("work"); else state.Add(message.Kind); } }
        public override ValueTask<object?> ExecuteJobAsync(SampleJob job, CancellationToken token)
        {
            if (++Entries > 1 && !holdBody) return ValueTask.FromResult<object?>("ok");
            var pending = new TaskCompletionSource<object?>(); if (Entries > 1) Pending = pending;
            token.Register(() => pending.TrySetCanceled(token)); return new(pending.Task);
        }
    }
    internal static void Require(bool ok, string why) { if (!ok) throw new InvalidOperationException(why); }
    /// <summary>Starts the guard and leaves its terminate in the store, due at 4,000: the oldest message of the partition.</summary>
    internal static async Task AddGuard(Worker first, InMemoryStore store, string model)
    {
        await store.AddAsync(new("guard-start", new(Guard), Kinds.Start, Start: new(model, "guard")));
        for (var i = 0; i < 5; i++) { await first.WokenAsync(null); await first.RunAsync(); }
        Require(await store.AddAsync(new("guard-stop", new(Guard), Kinds.Terminate, Due: 4_000)), "the guard's terminate was not accepted");
    }
    /// <summary>The owner's first poll reads only messages of the guard. It settles them before it reads anything else.</summary>
    internal static async Task SettleGuard(Worker owner, InMemoryStore store)
    {
        bool Left() => store.Messages.Values.Any(row => row.Message.Target.Id == Guard);
        await owner.PollAsync();
        for (var i = 0; i < 8 && Left(); i++)
        {
            await owner.LoadAsync(); await owner.FlushAsync();
            if (owner.Ready.Contains(Guard)) owner.RunTurn(Guard);
            await owner.FlushAsync();
        }
        Require(!Left() && !owner.Trial.Any(), "the owner did not settle the guard's terminate before anything else");
    }
    /// <summary>One poll, and what it read marked in the store.</summary>
    internal static async Task Page(Worker owner) { await Read(owner); await owner.FlushAsync(); }
    /// <summary>One poll and nothing after it: the owner knows what it read, and no later step of it has acted on that yet.</summary>
    internal static async Task Read(Worker owner) { await owner.LoadAsync(); await owner.PollAsync(); }
    public static IEnumerable<(string Label, Func<Task> Run)> Cases()
    {
        foreach (var qualified in new[] { false, true })
        foreach (var durable in new[] { false, true })
        {
            foreach (var command in new[] { "none", Kinds.Terminate, Kinds.Suspend, Kinds.Resume, Kinds.Delete })
            foreach (var fenced in new[] { false, true })
            foreach (var exhausted in new[] { false, true })
            foreach (var later in new[] { false, true })
            foreach (var entered in fenced ? new[] { false, true } : new[] { false })
                // In the fenced route "durable" is only where the control is. Without a control it would repeat a case.
                if (!(fenced && durable && command == "none"))
                    yield return ($"R15 selected job transition {qualified}/{durable}/{command}/{fenced}/{exhausted}/{later}/{entered}",
                        () => Run(qualified, durable, command, fenced, exhausted, later, entered, false, false));
            yield return ($"R15 deferred trial other partition {qualified}/{durable}",
                () => Run(qualified, durable, Kinds.Suspend, true, true, true, false, true, false));
            yield return ($"R15 deferred trial subsequent loss accounting {qualified}/{durable}",
                () => Run(qualified, durable, Kinds.Suspend, true, true, true, false, false, true));
        }
    }
    private static async Task Run(bool qualified, bool durable, string command, bool fenced, bool exhausted, bool later,
        bool entered, bool cross, bool retake)
    {
        const string id = "0/actor";
        var otherId = cross ? "1/other" : "0/other";
        var creation = qualified ? 1 : 0;
        long time = 100;
        var store = new InMemoryStore(cross ? 2 : 1, () => time); var model = new Probe(entered);
        var scheduler = new Queue(); var processGate = new TrialGate(); Worker? peer = null; var observedRetakeAttempts = -1;
        var thirdReadTimer = false;
        // Only the second owner may pass a job over. The owners under test run as an owner on a database does, without that.
        IActorType Actor(bool passesJobsOver = false)
        {
            IActorType actor = new WorkflowInstance([model]);
            if (passesJobsOver) actor = new TrialWithdrawalAuthority(actor, Guard);
            return actor;
        }
        async Task<Worker> Take(string name)
        {
            var owner = new Worker(name, 0, store, Actor(fenced && name == "second"), new()
            {
                Monotonic = () => time, Partitions = cross ? 2 : 1, Horizon = TimeSpan.FromSeconds(40),
                PollLimit = fenced ? name == "third" ? 1 : 500 : name == "second" ? 1 : name == "third" ? 2 : 500,
                TrialGroup = 1, MaxAttempts = exhausted ? 1 : 3, JobScheduler = name is "third" or "fourth" ? scheduler : null,
                Gate = name == "third" ? processGate : null,
                OnObservedDelivery = row =>
                {
                    if (name == "fourth" && row.Message.InboxKey == InboxKey.Ticket(id, "work", creation)) observedRetakeAttempts = row.Attempts;
                    if (name == "third" && row.Message.Id == "timer") thirdReadTimer = true;
                }
            });
            await new DurableHost([owner]).ActivateAsync(0); return owner;
        }
        async Task Drain(Worker owner)
        {
            scheduler.Drain();
            if (model.Pending?.Task.IsCompleted != false && owner.JobCompletion(id, "work", creation) is { } driver) await driver;
        }
        async Task Drive(Worker owner, int count, bool drain = false)
        {
            for (var i = 0; i < count; i++)
            {
                await owner.WokenAsync(null); await owner.RunAsync(); if (drain) await Drain(owner);
                if (peer is not null) { await peer.WokenAsync(null); await peer.RunAsync(); }
            }
        }
        Message Timer() => new("timer", new(id), "timer", Due: 5_000, TargetCreation: qualified ? 1 : null);
        Message Spawn() => new("spawn", new(id), "spawn", TargetCreation: qualified ? 1 : null);
        // A durable control is not due before the third owner: the second owner holds it without acting on it.
        Message Stop(long due) => new("stop", new(id), command, Due: due, TargetCreation: qualified ? 1 : null);

        await using var first = await Take("first");
        if (fenced) await AddGuard(first, store, model.Key);
        await store.AddAsync(new("start", new(id), Kinds.Start, Start: new(model.Key, "definition", Creation: qualified ? new(1, 0, "r15") : null)));
        await Drive(first, 5);
        if (fenced)
        {
            // The ticket is older than the timer, so the third owner reads it first.
            Require(first.Post(Spawn()), "spawn failed"); await Drive(first, 4);
            time = 200;
            if (durable && command != "none") Require(await store.AddAsync(Stop(20_000)), "future durable control was not accepted");
            await store.AddAsync(Timer());
            await Drive(first, 2);
        }
        else
        {
            await store.AddAsync(Timer());
            await Drive(first, 2);
            Require(first.Post(Spawn()), "spawn failed"); await Drive(first, 4);
            time = 200;
            if (durable && command != "none") Require(await store.AddAsync(Stop(4_000)), "future durable control was not accepted");
        }
        Require(model.Entries == 1 && store.Messages["timer"].Seen == first.Epoch, "real first body/timer prefix missing");
        time = 12_000; await using var second = await Take("second"); await Drive(second, 1);
        Require(store.Messages["timer"].Trial == second.Epoch, "timer did not genuinely select a trial before owner loss");
        time = 24_000; await using var third = await Take("third");
        Require(third.Post(new("future", new(id), "future", Due: 60_000, TargetCreation: qualified ? 1 : null)), "preload failed");
        if (fenced) await SettleGuard(third, store);
        await Page(third);
        if (fenced) Require(third.Trial.Count() == 1 && scheduler.Pending.Count == 1 && !thirdReadTimer, "healthy raw ticket was not genuinely fenced/queued before the failed timer was read");
        if (durable) await Page(third);
        else if (command != "none") Require(third.Post(Stop(4_000)), "volatile control failed");
        if (entered) { scheduler.Drain(); Require(model.Entries == 2 && model.Pending is not null, "entered control did not actually enter before the failed timer was read"); }
        if (fenced)
        {
            // The job's callback runs next, before any step of the owner that would set the fenced trial aside.
            await Read(third);
            Require(thirdReadTimer, "the third owner did not read the failed timer after it fenced the ticket");
        }
        if (!entered) await Drain(third);
        if (cross)
        {
            peer = new Worker("peer", 1, store, Actor(), new() { Monotonic = () => time, Partitions = 2, Gate = processGate });
            await new DurableHost([peer]).ActivateAsync(1);
        }
        try
        {
            Require((peer ?? third).Post(new("other-start", new(otherId), Kinds.Start,
                Start: new(model.Key, "bystander", Creation: qualified ? new(1, 0, "other") : null))), "bystander was not accepted");
            if (later) Require(third.Post(new("later", new(id), "later", TargetCreation: qualified ? 1 : null)), "later input was not accepted");
            if (entered)
            {
                await Drive(third, 8, true);
                Require(third.Trial.Any(t => t.Contains("work")) && !store.Instances.ContainsKey(otherId), "a genuinely entered trial yielded before its real completion");
                var driver = third.JobCompletion(id, "work", creation)!; model.Pending!.SetResult("genuine"); await driver;
            }
            else if (fenced && exhausted)
            {
                _ = third.Ready.ToArray();
                var ticket = store.Messages[InboxKey.Ticket(id, "work", creation)];
                Require(!third.Trial.Any() && ticket.Trial == third.Epoch && ticket.Attempts == 0,
                    "runtime yield erased durable trial evidence or retained a never-entered selection");
            }
            await Drive(third, 40, true); await third.BeatAsync();
            var active = third;
            Worker? fourth = null;
            try
            {
                if (command == Kinds.Suspend)
                {
                    Require(store.Instances[id].Suspended && store.Instances.ContainsKey(otherId) && !third.Trial.Any(), "suspend or partition progress remained behind a never-entered trial");
                    if (retake)
                    {
                        Require(store.Messages[InboxKey.Ticket(id, "work", creation)].Trial == third.Epoch, "deferred fence was not retained through suspension");
                        time += 11_000; fourth = await Take("fourth"); active = fourth; await fourth.PollAsync();
                        Require(observedRetakeAttempts == 1, "subsequent real loss did not charge the retained durable trial");
                    }
                    Require(active.Post(new("resume", new(id), Kinds.Resume, TargetCreation: qualified ? 1 : null)), "resume was not accepted");
                    await Drive(active, 40, true);
                }
                var row = store.Instances[id]; var state = Json.Read<List<string>>(row.State);
                var expected = command == Kinds.Terminate ? InstanceStatus.Cancelled : exhausted ? InstanceStatus.Faulted : InstanceStatus.Running;
                Require(row.Status == expected && row.Jobs is null && store.Messages.Count == 0 && store.Instances.ContainsKey(otherId) &&
                    active.Owns && !active.Trial.Any() && store.Ghost.Count == 0, "winning control, registry, durable input or partition progress stayed stranded");
                var healthyAdmitted = !exhausted && (fenced || command != Kinds.Terminate);
                Require(model.Entries == (entered || healthyAdmitted ? 2 : 1), "a deferred body entered, or a genuine healthy body was lost");
                Require(state.Count(s => s == Kinds.JobFinished) == (healthyAdmitted || entered && command != "none" ? 1 : 0), "no-entry path synthesized an authored job result or duplicated a genuine result");
                if (later) Require(state.Count(s => s == "later") == (!exhausted && command != Kinds.Terminate ? 1 : 0), "later ordinary input crossed or stalled behind the winning control");
            }
            finally { if (fourth is not null) await fourth.DisposeAsync(); }
        }
        finally { if (peer is not null) await peer.DisposeAsync(); }
    }
}
