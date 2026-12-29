namespace Elsa.Workflows.Engine.Simulation;

/// <summary>
/// #6485: an actor waiting on a timer due after the poll's horizon is not kept in memory. The owner writes the timer
/// unseen and does not hold it, so its memory stays within <see cref="WorkerOptions.MaxInstances"/> however many actors
/// wait; the poll reads each timer once it comes within the horizon and delivers it once. A timer due within the horizon
/// is still handed over in memory.
/// </summary>
internal static class LongTimerMemoryChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        const long start = 1_700_000_000_000;
        const int waiting = 64, capacity = 8;
        const long far = start + 60_000, near = start + 1_000;
        var now = start;
        var store = new InMemoryStore(1, () => now);
        var options = new WorkerOptions { MaxInstances = capacity, Monotonic = () => now - start };
        var owner = new Worker("long-timers", 0, store, new WorkflowInstance([new TimerModel()]), options);
        var activation = (await new DurableHost([owner]).ActivateAsync(0))!;
        var longs = Enumerable.Range(0, waiting).Select(n => InstanceRef.In(0, $"long-{n}")).ToArray();
        var close = InstanceRef.In(0, "near");
        foreach (var actor in longs)
            await store.AddAsync(new Message($"arm-{actor.Id}", actor, "arm", Json.Write(far), Start: TimerModel.Spec));
        await store.AddAsync(new Message("arm-near", close, "arm", Json.Write(near), Start: TimerModel.Spec));
        await Pump(activation);

        InMemoryStore.MessageRow? Timer(InstanceRef actor) => store.Messages.Values.SingleOrDefault(row => row.Message.Kind == "firing" && row.Message.Target == actor);
        check(longs.All(actor => Timer(actor) is { Seen: 0, Done: false }),
            "a timer due after the horizon is written unseen");
        check(!owner.Messages.Any(item => longs.Contains(item.Target)),
            "the owner holds no timer due after the horizon");
        check(owner.Instances.Count() <= capacity + 1,
            $"the owner keeps at most its capacity of waiting actors in memory ({owner.Instances.Count()} for {waiting + 1} waiting)");
        check(Timer(close) is { Seen: > 0 } && owner.Messages.Any(item => item.Target == close),
            "a timer due within the horizon is still handed over in memory");

        // Time moves as on a live node: the heartbeat renews the lease every couple of seconds.
        var beat = new NodeHeartbeat(owner.Node, store, [owner], Defaults.Lease, Defaults.Lease);
        while (now < far + 2_000)
        {
            now += 2_000;
            await beat.BeatAsync();
            await Pump(activation, steps: 4);
        }
        int Fired(InstanceRef actor) => Json.Read<TimerState>(store.Instances[actor.Id].State).Fired;
        check(longs.All(actor => Fired(actor) == 1) && Fired(close) == 1,
            $"the poll delivers each long timer once it comes due, and the near timer from memory (fired {string.Join(",", longs.Select(Fired).Distinct())}, near {Fired(close)})");
        await activation.DisposeAsync();
    }

    private static async Task Pump(IScopeActivation activation, int steps = 40)
    {
        for (var step = 0; step < steps; step++)
        {
            await activation.WokenAsync(null);
            await activation.RunAsync();
            await Task.Yield();
        }
    }

    public sealed class TimerState
    {
        public int Fired { get; set; }
    }

    private sealed class TimerModel : Model<TimerState>
    {
        public static readonly StartSpec Spec = new("long-timer", "probe");
        public override string Key => Spec.Model;

        protected override void Turn(ITurn turn, TimerState state)
        {
            foreach (var message in turn.Inbox)
                switch (message.Kind)
                {
                    case "arm":
                        turn.Send(turn.Instance.Ref, "firing", options: new SendOptions(DueAt: message.Read<long>()));
                        break;
                    case "firing":
                        state.Fired++;
                        break;
                }
        }
    }
}
