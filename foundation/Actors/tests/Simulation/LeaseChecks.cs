namespace Elsa.Actors.Simulation;

/// <summary>Deterministic delayed acknowledgement and in-flight effect witnesses, against the real worker and store.</summary>
internal static class LeaseChecks
{
    public static async Task<int> Run(Flaw flaw, Func<Action<bool, string>, Task> nativeChecks,
        Func<Action<bool, string>, Task> recoveryTimers, Func<Action<bool, string>, Task> cascadePages,
        Func<Action<bool, string>, Task> contributions)
    {
        int failures = 0;
        void Check(bool ok, string name) { Console.WriteLine($"{(ok ? "ok" : "FAIL")} {name}"); if (!ok) failures++; }
        await WorkerSetChecks.Run(Check);
        await AbsoluteTimerChecks.Run(Check);
        await LongTimerMemoryChecks.Run(Check);
        await FoundationClockChecks.Run(Check);
        await FoundationReferenceChecks.Run(Check);
        await FoundationChildReferences.Run(Check);
        await ActorListChecks.Run(Check);
        await ActorJournalChecks.Run(Check);
        await ActorInboxChecks.Run(Check);
        await ActorInboxChecks.PublicHold(Check);
        await ActorAdapterChecks.Run(Check);
        await FoundationEnvelopeChecks.Run(Check);
        await FoundationEnvelopeChecks.TerminalReserve(Check);
        await ActorAdapterChecks.EventAmbient(Check);
        await OrdinaryIngressChecks.Run(Check);
        await FoundationKeyIngressChecks.Run(Check);
        await IngressContractChecks.Run(Check);
        await InlineEphemeralChecks.Run(Check, Flaw.None);
        await InlineTrialChecks.Run(Check);
        await PublicOwnerChecks.Run(Check, Flaw.None);
        await FoundationJobDeadlineChecks.Run(Check);
        await OperatorIngressChecks.Run(Check);
        await OperatorIngressChecks.Fallback(Check);
        await FoundationMigrationDispatchChecks.Run(Check);
        await nativeChecks(Check);
        await recoveryTimers(Check);
        await PassTurnBudgetChecks.Run(Check);
        await FlushSizeChecks.Run(Check);
        await TenantPassChecks.Run(Check);
        await ScopeAgeChecks.Run(Check);
        await BacklogStoreChecks.Run(Check);
        await BacklogWorkerChecks.Run(Check);
        await StartBrakeChecks.Run(Check);
        await ParkHandoffCreditChecks.Run(Check);
        await ParkPageBoundsChecks.Run(Check);
        await ParkCoverageBudgetChecks.Run(Check);
        await ContractHeldRequestChecks.Run(Check, flaw);
        await OwnershipLossChecks.Run(Check);
        await FoundationEventSendChecks.Run(Check);
        await FoundationEventSendChecks.CheckPagedPublication(Check);
        await FoundationEventSendChecks.SubscriptionLifecycle(Check);
        await EventRequestChecks.Run(Check);
        await EventRequestChecks.Provenance(Check);
        await FoundationEventReferences.Run(Check);
        await FoundationTenantChecks.Run(Check);
        await CommandAuthorityChecks.Run(Check);
        await CommandAuthorityChecks.RunActor(Check);
        await CommandAuthorityChecks.RunCascade(Check);
        await cascadePages(Check);
        await RetirementCascadeChecks.Run(Check);
        await ParkDeleteChecks.Run(Check);
        await DelayedDeleteChecks.Run(Check);
        await contributions(Check);
        await ParkDrainCascadeChecks.Run(Check);
        await ParkCohortTupleChecks.Run(Check);
        await NodeLeaseChecks.Run(Check);
        await ReplyRegistrationChecks.Run(Check);
        await ReplyAdmissionChecks.Run(Check);
        await StarterContextChecks.Run(Check);
        await ChildCompletionChecks.Run(Check);
        await ChildCompletionRecoveryChecks.Run(Check);
        await HttpAmbientHistoryChecks.Run(Check);
        await GenerationSamplingChecks.Run(Check);
        await CheckLoadAfterEviction(Check);
        await CheckLoadDuringUnrelatedEvictions(Check);
        await CheckConcurrentProcessDeaths(Check);
        await CheckPolledStarts(Check);
        await CheckRecreatedNeighbors(Check);
        await CheckStarterAmbient(Check);
        await CheckEphemeralDuringLoad(Check);
        const string id = "0/subject";
        long time = 100;
        var store = new InMemoryStore(1, () => time);
        var wire = new DelayedCommit(store);
        int oldTurns = 0, newTurns = 0, oldJobs = 0, newJobs = 0, oldEffects = 0;
        SampleJob? oldContext = null, newContext = null;
        var effectFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var newWork = new TaskCompletionSource<object?>();
        var oldWork = new TaskCompletionSource<object?>();
        async ValueTask<object?> OldEffect()
        {
            oldJobs++;
            var result = await oldWork.Task; // deliberately non-cooperative external call
            oldEffects++;
            effectFinished.TrySetResult();
            return result;
        }
        Worker Owner(string node) => new(node, 0, wire, new WorkflowInstance([new Counter(), new HistoryProbe(), new Runner((job, _) =>
        {
            if (node == "old") { oldContext = job; return OldEffect(); }
            newContext = job;
            newJobs++; return new ValueTask<object?>(newWork.Task);
        })]), new WorkerOptions { Monotonic = () => time, Flaws = flaw, OnTurn = (_, _, _) => { if (node == "old") oldTurns++; else newTurns++; } });
        async Task Start(Worker owner) { await new DurableHost([owner]).ActivateAsync(0); await owner.PollAsync(); }
        async Task Drain(Worker owner, Func<bool> done)
        {
            for (var i = 0; i < 1000 && !done(); i++) { await owner.WokenAsync(null); await owner.RunAsync(); await Task.Yield(); }
            if (!done()) throw new InvalidOperationException("recovery did not drain");
        }
        // A delayed take response must not grant a full new lease measured from its arrival.
        wire.DelayTake = true;
        var delayedOwner = Owner("old");
        var take = new DurableHost([delayedOwner]).ActivateAsync(0).AsTask();
        await wire.Taken.Task.WaitAsync(TimeSpan.FromSeconds(5));
        time += 11_000; wire.TakeReply.SetResult(); await take;
        Check(!delayedOwner.Owns, "a delayed take acknowledgement cannot grant an already-expired local lease");
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        var fresh = Owner("fresh");
        await Start(fresh);
        fresh.Post(new Message("fresh", new InstanceRef(id), "probe", Start: new StartSpec("history-probe", "p")), fresh: true);
        await Drain(fresh, () => store.Instances.ContainsKey(id));
        Check(!Json.Read<HistoryState>(store.Instances[id].State).Again, "a fresh delivery has no observed history marker");
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        var old = Owner("old");
        await Start(old);
        await store.AddAsync(new Message("mark", new InstanceRef(id), "probe", Start: new StartSpec("history-probe", "p")));
        await old.PollAsync(); await old.LoadAsync();
        wire.DelayNext = true;
        var mark = old.FlushAsync();
        await wire.Landed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        time += 11_000;
        var replacement = Owner("new");
        await Start(replacement);
        await Drain(replacement, () => store.Instances.ContainsKey(id));
        wire.Reply.SetResult(); await mark;
        old.RunTurn(id);
        Check(!old.Owns && oldTurns == 0, "delayed seen-mark acknowledgement cannot start an expired turn");
        var history = Json.Read<HistoryState>(store.Instances[id].State);
        Check(newTurns > 0 && history.Count == 1 && history.Again, "new owner observes prior delivery history and applies the message once");

        // A ticket's creating commit lands, but its reply is delayed until after a takeover.
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        oldTurns = newTurns = oldJobs = newJobs = 0; old = Owner("old"); await Start(old);
        await store.AddAsync(new Message("go", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
        await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id);
        wire.DelayNext = true; var ticket = old.FlushAsync(); await wire.Landed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        time += 11_000; replacement = Owner("new"); await Start(replacement);
        await Drain(replacement, () => newJobs == 1);
        wire.Reply.SetResult(); await ticket;
        Check(!old.Owns && oldJobs == 0, "delayed ticket commit acknowledgement cannot start an expired job");
        newWork.SetResult("done");
        await Drain(replacement, () => Json.Read<RunnerState>(store.Instances[id].State).Log.Contains("result work"));
        Check(newJobs == 1 && Json.Read<RunnerState>(store.Instances[id].State).Log.Count(x => x == "result work") == 1,
            "fresh owner runs the recovered ticket and commits one result");

        // Scheduler dispatch itself may be delayed; it must recheck before invoking the job body.
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        var scheduler = new HeldScheduler();
        oldJobs = 0;
        old = new Worker("scheduled", 0, wire, new WorkflowInstance([new Runner((_, _) => { oldJobs++; return new ValueTask<object?>((object?)null); })]),
            new WorkerOptions { Monotonic = () => time, Flaws = flaw, JobScheduler = scheduler });
        await Start(old);
        await store.AddAsync(new Message("scheduled", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
        await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id); await old.FlushAsync();
        Check(scheduler.Count > 0, "a job was queued on the scheduler before expiry");
        time += 11_000; scheduler.RunAll();
        await old.RunAsync();
        Check(oldJobs == 0 && !old.Owns, "a queued job does not begin after the local deadline");
        if (flaw.HasFlag(Flaw.IgnoreLeaseDeadline)) return failures == 0 ? 0 : 1; // the deliberately broken dispatch has already executed
        newJobs = 0; newWork = new TaskCompletionSource<object?>();
        replacement = Owner("new"); await Start(replacement); await Drain(replacement, () => newJobs == 1);
        newWork.SetResult("done");
        await Drain(replacement, () => Json.Read<RunnerState>(store.Instances[id].State).Log.Contains("result work"));
        Check(newJobs == 1, "fresh owner drains a ticket declined by the expired scheduler dispatch");

        // A renewal can land before the old deadline while its acknowledgement is delayed beyond it.
        // A job discarded in that gap must force this generation to stand down even when that reply arrives.
        foreach (var queued in new[] { true, false })
        {
            time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
            var expired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = new TaskCompletionSource<object?>();
            int attempts = 0;
            var pausedScheduler = new HeldScheduler();
            old = new Worker("overlap", 0, wire, new WorkflowInstance([new Runner((_, _) =>
            {
                attempts++;
                return new ValueTask<object?>(running.Task);
            })]), new WorkerOptions { Monotonic = () => time, OnExpiredJob = () => expired.TrySetResult(),
                JobScheduler = queued ? pausedScheduler : null });
            await Start(old);
            await store.AddAsync(new Message("overlap", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
            await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id); await old.FlushAsync();
            Check(queued ? pausedScheduler.Count > 0 : attempts == 1, $"{(queued ? "queued" : "running")} job prepared before renewal");
            time += 5_000;
            var landed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.HeartbeatReply = async answer =>
            {
                landed.SetResult();
                await wire.Reply.Task;
                return answer;
            };
            var beat = new NodeHeartbeat(old.Node, wire, [old], Defaults.Lease, Defaults.Lease);
            var delayedBeat = beat.BeatAsync();
            await landed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            time += 6_000;
            if (queued) pausedScheduler.RunAll(); else running.SetResult("late");
            await expired.Task.WaitAsync(TimeSpan.FromSeconds(5));
            wire.Reply.SetResult(); await delayedBeat;
            await old.RunAsync();
            Check(!old.Owns, $"{(queued ? "queued dispatch" : "completed body")} expiry cannot be revived by a late renewal acknowledgement");
            if (old.Owns) continue; // red baseline: do not hide the stuck owner by taking over for it
            time += 10_000; newJobs = 0; newWork = new TaskCompletionSource<object?>();
            replacement = Owner("new"); await Start(replacement); await Drain(replacement, () => newJobs == 1);
            newWork.SetResult("done");
            await Drain(replacement, () => Json.Read<RunnerState>(store.Instances[id].State).Log.Contains("result work"));
            Check(newJobs == 1, $"replacement drains the {(queued ? "queued" : "completed")} ticket after stand-down");
        }

        // A timely acknowledged renewal advances the window; a body completing after the old deadline remains valid.
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        oldJobs = oldEffects = 0; oldWork = new TaskCompletionSource<object?>();
        effectFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        old = Owner("old"); await Start(old);
        await store.AddAsync(new Message("renewed", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
        await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id); await old.FlushAsync();
        Check(oldJobs == 1, "renewal witness started its job");
        time += 5_000; await new NodeHeartbeat(old.Node, wire, [old], Defaults.Lease, Defaults.Lease).BeatAsync();
        time += 6_000; oldWork.SetResult("valid"); await effectFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Drain(old, () => Json.Read<RunnerState>(store.Instances[id].State).Log.Contains("result work"));
        Check(old.Owns && oldEffects == 1, "a timely renewal permits a result after the prior deadline");

        // A queued callback from an old generation must not use the same Worker's new lease after it retakes.
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        scheduler = new HeldScheduler(); oldJobs = 0;
        old = new Worker("retaking", 0, wire, new WorkflowInstance([new Runner((_, _) => { oldJobs++; return new ValueTask<object?>((object?)null); })]),
            new WorkerOptions { Monotonic = () => time, Flaws = flaw, JobScheduler = scheduler });
        await Start(old);
        await store.AddAsync(new Message("retake", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
        await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id); await old.FlushAsync();
        Check(scheduler.Count > 0, "old-generation work was queued before retake");
        time += 11_000; await old.RunAsync(); await Start(old);
        scheduler.RunAll();
        Check(old.Owns && oldJobs == 0, "cancelled queued work does not run after the same worker retakes");

        // Enter a scheduled delegate before cancellation, then retake before it reaches the guard. This tests the
        // generation check itself; the earlier queued-work test is stopped by scheduler token cancellation.
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        scheduler = new HeldScheduler(); oldJobs = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowGuard = new ManualResetEventSlim();
        old = new Worker("entered", 0, wire, new WorkflowInstance([new Runner((_, _) => { Interlocked.Increment(ref oldJobs); return new ValueTask<object?>((object?)null); })]),
            new WorkerOptions { Monotonic = () => time, Flaws = flaw, JobScheduler = scheduler,
                BeforeScheduledJobCheck = () => { entered.TrySetResult(); if (!allowGuard.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("guard release"); } });
        await Start(old);
        await store.AddAsync(new Message("entered", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
        await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id); await old.FlushAsync();
        var runningScheduler = Task.Run(scheduler.RunAll);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await old.DisposeAsync(); await Start(old);
        allowGuard.Set(); await runningScheduler.WaitAsync(TimeSpan.FromSeconds(5));
        Check(old.Owns && oldJobs == 0, "an entered old-generation callback cannot borrow a renewed lease");

        // Pause inside the clock read after the first generation check. Retake writes a later deadline before the
        // old callback returns from the clock. It must not combine an old generation with the replacement deadline.
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        scheduler = new HeldScheduler(); oldJobs = 0;
        var clockEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var allowClock = new ManualResetEventSlim();
        int schedulerThread = 0, blockClock = 1;
        long BlockingClock()
        {
            if (Environment.CurrentManagedThreadId == Volatile.Read(ref schedulerThread) && Interlocked.Exchange(ref blockClock, 0) == 1)
            {
                clockEntered.TrySetResult();
                if (!allowClock.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("clock release");
            }
            return Volatile.Read(ref time);
        }
        old = new Worker("clock-race", 0, wire, new WorkflowInstance([new Runner((_, _) => { Interlocked.Increment(ref oldJobs); return new ValueTask<object?>((object?)null); })]),
            new WorkerOptions { Monotonic = BlockingClock, Flaws = flaw, JobScheduler = scheduler,
                BeforeScheduledJobCheck = () => Volatile.Write(ref schedulerThread, Environment.CurrentManagedThreadId) });
        await Start(old);
        await store.AddAsync(new Message("clock-race", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
        await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id); await old.FlushAsync();
        var clockRace = Task.Run(scheduler.RunAll);
        await clockEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Interlocked.Add(ref time, 11_000);
        await old.DisposeAsync(); await Start(old);
        allowClock.Set(); await clockRace.WaitAsync(TimeSpan.FromSeconds(5));
        Check(old.Owns && oldJobs == 0, "an old callback cannot combine its generation with a retaken lease's deadline");

        // Work that began before the local deadline may still have an outside effect after the lease expires.
        time += 20_000; store = new InMemoryStore(1, () => time); wire = new DelayedCommit(store);
        oldJobs = newJobs = oldEffects = 0; oldWork = new TaskCompletionSource<object?>(); newWork = new TaskCompletionSource<object?>();
        effectFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        old = Owner("old"); await Start(old);
        oldContext = newContext = null;
        await store.AddAsync(new Message("go2", new InstanceRef(id), "go", Json.Write("work"), Start: Runner.Spec));
        await old.PollAsync(); await old.LoadAsync(); await old.FlushAsync(); old.RunTurn(id); await old.FlushAsync();
        Check(oldJobs == 1, "the first job began before expiry");
        time += 11_000; old.RunTurn("0/not-ready");
        replacement = Owner("new"); await Start(replacement); await Drain(replacement, () => newJobs == 1);
        oldWork.SetResult("late outside effect"); newWork.SetResult("done");
        await effectFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Drain(replacement, () => Json.Read<RunnerState>(store.Instances[id].State).Log.Contains("result work"));
        Check(oldJobs == 1 && oldEffects == 1 && newJobs == 1, "an already-running external effect can finish after expiry and overlap recovery");
        var earlierAttempt = oldContext?.AttemptId;
        var recoveredAttempt = newContext?.AttemptId;
        Check(earlierAttempt is { Length: > 0 } && recoveredAttempt is { Length: > 0 } && earlierAttempt != recoveredAttempt &&
              oldContext is { AttemptNumber: 1 } && newContext is { AttemptNumber: 1 } &&
              oldContext.AttemptId == earlierAttempt && newContext.AttemptId == recoveredAttempt,
            "the real old and recovered executions have stable distinct attempt ids and safe execution lower bounds");
        return failures == 0 ? 0 : 1;
    }

    private static async Task CheckLoadDuringUnrelatedEvictions(Action<bool, string> check)
    {
        var store = new InMemoryStore(1, () => 100);
        var wire = new DelayedCommit(store);
        await using var owner = new Worker("one-read", 0, wire, new WorkflowInstance([new Counter()]),
            new() { MaxInstances = 0, Monotonic = () => 100 });
        await new DurableHost([owner]).ActivateAsync(0);
        var requested = InstanceRef.In(0, "requested");
        owner.Post(new("pending", requested, "wake"));
        var reply = new TaskCompletionSource();
        wire.AfterLoad = _ => reply.Task;
        var lookup = owner.LoadAsync();
        for (var n = 0; n < 16; n++)
        {
            var other = InstanceRef.In(0, $"other-{n}");
            owner.Post(new($"add-{n}", other, "add", Json.Write(new Add("one")), Start: Counter.Spec), fresh: true);
            owner.RunTurn(other.Id);
            await owner.FlushAsync();
        }
        reply.SetResult();
        await lookup;
        check(owner.Evicted == 16 && !owner.NeedsLoad && owner.Ready.Contains(requested.Id) && wire.LoadCalls == 1,
            "unrelated evictions preserve the pending lookup and its delivery");
    }

    private static async Task CheckConcurrentProcessDeaths(Action<bool, string> check)
    {
        var world = new World(new Config(2, 2, Flaw.None)) { Auto = true };
        var owners = new[] { world.Of(0, 0), world.Of(1, 1) };
        foreach (var actor in owners)
        {
            await actor.Runtime.ActivateAsync(actor.Partition);
            var target = InstanceRef.In(actor.Partition, "fatal");
            world.Apply(new("add", M: new($"birth-{actor.Node}", target, "dierun", Start: Fragile.Spec)));
            await actor.Worker.PollAsync();
            await actor.Worker.LoadAsync();
            await actor.Worker.FlushAsync();
            actor.Worker.RunTurn(target.Id);
        }
        // Both acknowledgements start their lethal jobs before the next public simulation action.
        foreach (var actor in owners) await actor.Worker.FlushAsync();
        world.Apply(new("tick", A: 1));
        foreach (var survivor in owners.Where(a => !a.Dead)) await survivor.Worker.RunAsync();
        var stopped = owners.All(a => a.Dead) && world.Store.Instances.Values.All(row => row.Revision == 1);
        var result = world.Settle();
        check(stopped && result is null && world.Store.Instances.Values.All(row => row.Status == InstanceStatus.Faulted),
            $"both lethal-job owners stop before a completion can advance either row: stopped={stopped}, settlement={result ?? "healthy"}");
    }

    private static async Task CheckStarterAmbient(Action<bool, string> check)
    {
        foreach (var posted in new[] { false, true })
        {
            long time = 100;
            var store = new InMemoryStore(1, () => time);
            await using var owner = new Worker("ambient", 0, store, new WorkflowInstance([new Http(0, (_, _) => new((object?)null))]),
                new() { Monotonic = () => time });
            await new DurableHost([owner]).ActivateAsync(0);
            var id = InstanceRef.In(0, "actor");
            owner.Post(new("start", id, Kinds.Start, Start: Http.Spec(Http.Wait) with { Creation = new(1, 0, "g1") }),
                fresh: true, ambient: Http.StarterAmbient(id, 1, 0));
            await Pump(owner);
            var future = new Message("future", id, Kinds.Start, TargetCreation: 2, Due: time + 2000,
                Start: Http.Spec(Http.Respond) with { Creation = new(2, 1, "g2") });
            if (posted) owner.Post(future, ambient: Http.StarterAmbient(id, 2, 0));
            else { await store.AddAsync(future); await owner.PollAsync(); }
            owner.Post(new("join", id, "resume", TargetCreation: 1));
            await Pump(owner); time += 350; await Pump(owner);
            var first = store.Instances[id.Id];
            owner.Post(new("retire", id, Kinds.Delete, TargetCreation: 1)); await Pump(owner);
            time += 2100; await owner.PollAsync(); await Pump(owner);
            var next = store.Instances[id.Id];
            check(first.Creation == 1 && first.Status == InstanceStatus.Finished &&
                Json.Read<HttpState>(first.State).Ambient.SequenceEqual(["seen@0", "seen@0", "seen@0"]) &&
                next.Creation == 2 && Json.Read<HttpState>(next.State).Ambient.SequenceEqual(posted ? ["seen@0"] : Array.Empty<string>()),
                $"ambient follows the selected creator across a resume and a pending successor, local successor={posted}");
        }

        static async Task Pump(Worker owner)
        {
            for (var pass = 0; pass < 12; pass++) { await owner.PollAsync(); await owner.RunAsync(); }
        }
    }

    private static async Task CheckPolledStarts(Action<bool, string> check)
    {
        foreach (var traffic in new[] { false, true })
        {
            var store = new InMemoryStore(1, () => 100);
            var wire = new DelayedCommit(store);
            await using var owner = new Worker("polled", 0, wire, new WorkflowInstance([new Counter()]),
                new() { MaxBatch = 500, PollLimit = 500, Monotonic = () => 100 });
            await new DurableHost([owner]).ActivateAsync(0);
            Message Start(string name) => new(name, InstanceRef.In(0, name), "add", Json.Write(new Add(name)), Start: Counter.Spec);
            var waiting = traffic ? new[] { Start("z-waiting") } : Enumerable.Range(0, 12).Select(n => Start($"batch-{n}")).ToArray();
            if (traffic)
            {
                owner.Post(new("future", waiting[0].Target, "wake", Due: 100_000));
                await owner.RunAsync();
            }
            foreach (var item in waiting) await store.AddAsync(item);
            await owner.PollAsync();
            var reads = wire.LoadCalls;
            for (var pass = 0; pass < 2; pass++)
            {
                if (traffic) owner.Post(Start($"a-fresh-{pass}"), fresh: true);
                await owner.RunAsync();
            }
            var complete = waiting.All(m => store.Instances.TryGetValue(m.Target.Id, out var row) && row.Revision == 1 &&
                Json.Read<CounterState>(row.State).Ids.SequenceEqual([m.Id]) && store.Messages.GetValueOrDefault(m.InboxKey) is not { Done: false });
            var fresh = !traffic || store.Instances.Count == 3;
            // With traffic the one start is for an id whose lookup already found no row: the owner starts it without asking again.
            check(complete && fresh && wire.LoadCalls - reads == (traffic ? 0 : 1),
                $"polled starts complete in two ordinary passes, with one lookup for those not looked up yet, traffic={traffic}, completed={complete}, rows={store.Instances.Count}, additional lookups={wire.LoadCalls - reads}");
        }
    }

    private static async Task CheckRecreatedNeighbors(Action<bool, string> check)
    {
        foreach (var mode in new[] { "no traffic", "early target", "late target" })
        {
            var store = new InMemoryStore(1, () => 100);
            var wire = new DelayedCommit(store);
            await using var owner = new Worker("reuse", 0, wire, new WorkflowInstance([new Counter()]), new() { MaxInstances = 100, Monotonic = () => 100 });
            await new DurableHost([owner]).ActivateAsync(0);
            var neighbors = Enumerable.Range(0, 3).Select(n => InstanceRef.In(0, $"middle-{n}")).ToArray();
            foreach (var id in neighbors)
            {
                owner.Post(new("birth-" + id.Id, id, "add", Json.Write(new Add("born")), TargetCreation: 1,
                    Start: Counter.Spec with { Creation = new(1, 0, id.Id) }), fresh: true);
                await owner.RunAsync();
                owner.Post(new("stop-" + id.Id, id, Kinds.Terminate, TargetCreation: 1)); await owner.RunAsync();
                owner.Post(new("delete-" + id.Id, id, Kinds.Delete, TargetCreation: 1)); await owner.RunAsync();
            }
            var victim = InstanceRef.In(0, mode == "early target" ? "early" : "z-waiting");
            var input = new Message("waiting", victim, "add", Json.Write(new Add("target")), Start: Counter.Spec);
            await store.AddAsync(input); await owner.PollAsync();
            var reads = wire.LoadCalls;
            var correct = neighbors.All(id => store.Instances[id.Id] is { Retired: true, Creation: 1 });
            for (var pass = 0; pass < 12; pass++)
            {
                if (mode != "no traffic")
                    foreach (var id in neighbors)
                    {
                        var previous = store.Instances[id.Id];
                        if (id == neighbors[pass % neighbors.Length])
                        {
                            var generation = previous.Creation + 1; var start = $"recreate-{pass}";
                            correct &= previous.Retired;
                            owner.Post(new(start, id, "add", Json.Write(new Add(start)), TargetCreation: generation,
                                Start: Counter.Spec with { Creation = new(generation, previous.Creation, start) }));
                        }
                        else if (!previous.Retired) owner.Post(new($"control-{pass}-{id.Id}", id,
                            previous.Status == InstanceStatus.Running ? Kinds.Terminate : Kinds.Delete, TargetCreation: previous.Creation));
                    }
                await owner.RunAsync();
                if (mode != "no traffic")
                {
                    var born = store.Instances[neighbors[pass % neighbors.Length].Id];
                    correct &= !born.Retired && Json.Read<CounterState>(born.State).Ids.SequenceEqual([$"recreate-{pass}"]);
                }
                if (pass == 1) correct &= store.Instances.ContainsKey(victim.Id);
            }
            check(correct && store.Instances.GetValueOrDefault(victim.Id) is { Revision: 1 } row && Json.Read<CounterState>(row.State).Ids.SequenceEqual(["waiting"]) &&
                store.Messages.GetValueOrDefault(input.InboxKey) is not { Done: false } && wire.LoadCalls - reads == 1 &&
                neighbors.All(id => store.Instances[id.Id].Creation == (mode == "no traffic" ? 1 : 5)),
                $"qualified recreations preserve progress at an unrelated id, {mode}, waiting applied={store.Instances.ContainsKey(victim.Id)}, lookups={wire.LoadCalls - reads}");
        }
    }

    private static async Task CheckEphemeralDuringLoad(Action<bool, string> check)
    {
        var store = new InMemoryStore(1, () => 100);
        var wire = new DelayedCommit(store);
        await using var owner = new Worker("inline", 0, wire, new WorkflowInstance([new Counter(), new Sequence()]),
            new() { MaxInstances = 0, Monotonic = () => 100 });
        await new DurableHost([owner]).ActivateAsync(0);
        void Inline(string id) => owner.Post(new(id, InstanceRef.In(0, id), Kinds.Start, Start: Sequence.Spec(1, Sequence.Ephemeral)), fresh: true);
        Inline("standalone");
        await owner.RunAsync();
        var standalone = wire.LoadCalls == 0 && wire.CommitCalls == 0 && !owner.Messages.Any();
        var target = InstanceRef.In(0, "durable");
        owner.Post(new("seed", target, "add", Json.Write(new Add("seed")), Start: Counter.Spec), fresh: true);
        owner.RunTurn(target.Id);
        await owner.FlushAsync();
        owner.Post(new("second", target, "add", Json.Write(new Add("second"))));
        var arrivals = 0;
        wire.AfterLoad = _ => { Inline($"inline-{++arrivals}"); return Task.CompletedTask; };
        await owner.RunAsync();
        await owner.RunAsync();
        var row = store.Instances[target.Id];
        check(standalone && arrivals == 1 && wire.LoadCalls == 1 && wire.CommitCalls == 2 &&
            row.Revision == 2 && store.Instances.Count == 1 && !owner.Messages.Any() && !owner.NeedsLoad,
            $"an inline Ephemeral actor finishes without a read or commit of its own, also one that arrives during a lookup: standalone={standalone}, lookups={wire.LoadCalls}, commits={wire.CommitCalls}, arrivals={arrivals}");
    }

    private static async Task CheckLoadAfterEviction(Action<bool, string> check)
    {
        var store = new InMemoryStore(1, () => 100);
        var wire = new DelayedCommit(store);
        await using var owner = new Worker("owner", 0, wire, new WorkflowInstance([new Counter()]),
            new() { MaxInstances = 0, Monotonic = () => 100 });
        await new DurableHost([owner]).ActivateAsync(0);
        var target = InstanceRef.In(0, "evicted");
        owner.Post(new("first", target, "add", Json.Write(new Add("one")), Start: Counter.Spec), fresh: true);
        owner.RunTurn(target.Id);
        owner.Post(new("unloaded", InstanceRef.In(0, "other"), "wake"));
        var reply = new TaskCompletionSource();
        wire.AfterLoad = _ => reply.Task;
        var missing = owner.LoadAsync(); // includes the fresh actor before its first commit
        await owner.FlushAsync();
        var evicted = owner.Evicted > 0 && store.Instances[target.Id].Revision == 1 && owner.Instances.All(s => s.Id != target.Id);
        owner.Post(new("second", target, "add", Json.Write(new Add("two"))));
        reply.SetResult();
        await missing;
        var needsOwnRead = owner.NeedsLoad && owner.Instances.All(s => s.Id != target.Id);
        await owner.LoadAsync();
        var current = owner.Instances.Single(s => s.Id == target.Id).Row?.Revision;
        owner.RunTurn(target.Id);
        await owner.FlushAsync();
        var row = store.Instances[target.Id];
        check(evicted && needsOwnRead && current == 1 && row.Revision == 2 && Json.Read<CounterState>(row.State).Ids.SequenceEqual(["first", "second"]),
            $"delayed Load across same-owner eviction and new delivery: evicted={evicted}, needs own read={needsOwnRead}, loaded={current}, committed={row.Revision}");
    }
}

internal sealed class HistoryState { public int Count { get; set; } public bool Again { get; set; } }
internal sealed class HistoryProbe : Model<HistoryState>
{
    public override string Key => "history-probe";
    protected override void Turn(ITurn turn, HistoryState state)
    {
        state.Count++;
        state.Again = turn.Inbox.Any(turn.Redelivered);
        turn.SetStatus(InstanceStatus.Finished);
    }
}
