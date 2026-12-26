using Elsa.Workflows.Engine.Persistence.InMemory;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Simulation;

internal static class StartBrakeChecks
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly IReadOnlySet<int> Left = new HashSet<int> { 0, 1 };
    private static readonly IReadOnlySet<int> Right = new HashSet<int> { 2, 3 };

    internal static async Task Run(Action<bool, string> check)
    {
        Pace(check);
        Levels(check);
        Silence(check);
        Count(check);
        Hosts(check);
        Publication(check);
        await Owner(check);
    }

    private static void Pace(Action<bool, string> check)
    {
        var brake = New();
        brake.Refresh("a", Left, 100_000);
        check(!brake.IsBehind, "a host that has not measured its pace is not behind, whatever waits for it");
        brake.Worked("a", Second / 2, 5);
        check(!brake.IsBehind, "half a second of work is no measurement");

        var idle = New();
        idle.Refresh("a", Left, 0);
        idle.Worked("a", Second, 10);
        idle.Refresh("a", Left, 1_000);
        check(!idle.IsBehind, "work on starts that did not wait says nothing about the pace");

        brake = Paced(100);
        brake.Refresh("a", Left, 1_000);
        check(Wait(brake) == 10_000, "the wait is what waits, divided by what an owner begins in a second of work");
        brake.Worked("a", Second / 2, 100);
        brake.Worked("a", Second / 2, 100);
        check(Wait(brake) == 4_000, "passes add up to a measurement, and a faster pace is believed at once");
        brake.Refresh("a", Left, 1_500);
        brake.Worked("a", Second, 100);
        check(Wait(brake) == 9_333, "a slower pace is believed by half");

        var quiet = Paced(100);
        quiet.Refresh("a", Left, 0);
        quiet.Worked("a", TimeSpan.FromMinutes(1), 0);
        quiet.Refresh("a", Left, 500);
        check(quiet.IsBehind, "a quiet host keeps the pace that it measured last");
    }

    private static void Levels(Action<bool, string> check)
    {
        var changes = new List<(bool Behind, TimeSpan Wait)>();
        var brake = Paced(100);
        brake.Changed = (behind, wait) => changes.Add((behind, wait));
        brake.Refresh("a", Left, 499);
        check(!brake.IsBehind, "a wait under the upper level leaves the host as it was");
        brake.Refresh("a", Left, 500);
        check(brake.IsBehind && changes is [(true, var wait)] && wait == 5 * Second, "at the upper level the host is behind, and says so once");
        brake.Refresh("a", Left, 201);
        check(brake.IsBehind && changes.Count == 1, "between the levels a host that is behind stays behind");
        brake.Refresh("a", Left, 200);
        check(!brake.IsBehind && changes is [_, (false, _)], "at the lower level the host has caught up, and says so once");
        brake.Refresh("a", Left, 499);
        check(!brake.IsBehind && changes.Count == 2, "between the levels a host that has caught up stays so");

        var slow = Paced(1);
        slow.Refresh("a", Left, 63);
        check(!slow.IsBehind, "63 waiting starts never make a host behind");
        slow.Refresh("a", Left, 64);
        check(slow.IsBehind, "64 waiting starts can");
    }

    private static void Silence(Action<bool, string> check)
    {
        var clock = new Clock();
        var brake = New(clock);
        brake.Refresh("a", Left, 1_000);
        clock.Advance(4 * Second);
        brake.Accepted(0);
        check(!brake.IsBehind, "a host without a pace is not behind while its owner has taken 4 seconds over a pass");
        clock.Advance(Second);
        brake.Refresh("a", Left, 1_000);
        check(Wait(brake) == 5_000, "it is behind once an owner that starts wait for has not ended a pass for 5 seconds, whatever the store counts");
        brake.Worked("a", 5 * Second, 100);
        check(Wait(brake) == 45_000, "when the pass ends, the pace that it showed decides");

        brake = Paced(100, clock);
        clock.Advance(TimeSpan.FromHours(1));
        brake.Refresh("a", Left, 64);
        check(!brake.IsBehind, "an owner is silent from when starts began to wait for it, not from its last pass");
        clock.Advance(5 * Second);
        brake.Refresh("b", Right, 1);
        check(brake.IsBehind, "which makes a host with a pace behind too, whatever its other owners do");
        brake.Worked("a", Second / 100, 0);
        check(!brake.IsBehind, "the host has caught up when the pass ends and few starts wait");

        brake.Worked("a", Second, 64);
        brake.Worked("b", Second, 1);
        clock.Advance(TimeSpan.FromHours(1));
        for (var start = 0; start < 64; start++) brake.Accepted(0);
        check(!brake.IsBehind, "nor from before the first start that the host accepted for it");
        brake.Worked("a", Second, 64);
        brake.Refresh("b", Right, 64);
        clock.Advance(TimeSpan.FromHours(1));
        brake.Worked("b", Second / 100, 0);
        check(!brake.IsBehind, "an owner that no start waits for is not silent");

        clock.Advance(TimeSpan.FromHours(1));
        brake.Refresh("b", Right, 0);
        brake.Refresh("a", Left, 63);
        clock.Advance(TimeSpan.FromHours(1));
        brake.Refresh("b", Right, 0);
        check(!brake.IsBehind, "63 starts never make a host behind, however long they wait");
    }

    private static void Count(Action<bool, string> check)
    {
        var brake = Paced(100);
        brake.Refresh("a", Left, 0);
        for (var start = 0; start < 1_000; start++) brake.Accepted(2);
        check(!brake.IsBehind, "a start stored for another host's owner does not count");
        for (var start = 0; start < 499; start++) brake.Accepted(start % 2);
        check(!brake.IsBehind, "499 stored starts are under the upper level at 100 a second");
        brake.Accepted(0);
        check(brake.IsBehind, "the 500th stored start reaches it");
        brake.Worked("a", Second / 10, 300);
        check(!brake.IsBehind, "the starts that an owner begins no longer wait");

        brake.Refresh("a", Left, 10);
        brake.Worked("a", Second / 10, 50);
        for (var start = 0; start < 499; start++) brake.Accepted(0);
        var before = brake.IsBehind;
        brake.Accepted(0);
        check(!before && brake.IsBehind, "an owner that begins more starts than the host knew of leaves none waiting, not fewer than none");

        brake.Refresh("a", Left, 0);
        check(!brake.IsBehind, "the store's count at a heartbeat replaces the host's own");
    }

    private static void Hosts(Action<bool, string> check)
    {
        var brake = Paced(100);
        brake.Refresh("b", Right, 100);
        brake.Worked("b", Second, 100);
        check(string.Join(' ', brake.LocalNodes) == "a b", "the brake knows the owners of its host");
        brake.Refresh(new HashSet<int>(), 6);
        brake.Refresh("a", Left, 600);
        brake.Refresh("b", Right, 399);
        check(!brake.IsBehind && !brake.IsBehindAt(0), "999 starts wait under 5 seconds for two owners that begin 100 a second each");
        brake.Refresh("b", Right, 400);
        check(brake.IsBehind && brake.IsBehindAt(0) && brake.IsBehindAt(2), "the owners of a host are behind together");
        check(!brake.IsBehindAt(4), "a partition of a host that keeps up stays open");
        check(!brake.IsBehindEverywhere, "so a start still has somewhere to go");

        brake.Refresh(new HashSet<int> { 4 }, 6);
        check(brake.IsBehindAt(4) && !brake.IsBehindAt(5) && !brake.IsBehindEverywhere,
            "a partition of another host that is behind is closed, and one without an owner is not");
        brake.Refresh(new HashSet<int> { 4, 5 }, 6);
        check(brake.IsBehindEverywhere, "a start has nowhere to go once every partition has an owner on a host that is behind");
        brake.Refresh("a", Left, 0);
        brake.Refresh("b", Right, 0);
        check(!brake.IsBehindAt(0) && brake.IsBehindAt(4) && !brake.IsBehindEverywhere, "this host has caught up while the other is still behind");

        check(!New().IsBehindEverywhere, "a host that has heard nothing from the store yet refuses nothing");
    }

    private static void Publication(Action<bool, string> check)
    {
        var brake = Paced(100);
        check(brake.ToPublish("a") == 0, "an owner's first heartbeat clears what an earlier process left in the store");
        brake.Published("a", 0);
        check(brake.ToPublish("a") is null, "nothing is written while the store holds what the host knows");
        brake.Refresh("a", Left, 700);
        check(brake.ToPublish("a") == 7_000 && brake.ToPublish("b") == 7_000, "every owner of a host that is behind publishes the host's wait");
        brake.Published("a", 7_000);
        brake.Refresh("a", Left, 300);
        check(brake.ToPublish("a") == 3_000, "a wait that changed is published again");
        brake.Published("a", 3_000);
        brake.Refresh("a", Left, 100);
        check(brake.ToPublish("a") == 0, "a host that has caught up publishes that");

        var refused = StartBrake.Refuse("arrival").Admission;
        check(refused.Reason == Contract.RefusalReason.NodeBusy && refused.RetryAfter == Second,
            "a start that would wait too long is refused as NodeBusy, to try again in a second");
    }

    /// <summary>What an owner tells the brake after each pass.</summary>
    private static async Task Owner(Action<bool, string> check)
    {
        var clock = 0L;
        var store = new InMemoryStore(1, () => 1_701_700_000_000);
        var passes = new List<(TimeSpan Time, int Starts)>();
        var actor = new Started();
        var router = new ActorTypeRouter(new WorkflowInstance([new Noted()]), new Dictionary<string, IActorType> { [actor.Type] = new ActorAdapter(store, actor) });
        var options = new WorkerOptions
        {
            Monotonic = () => clock,
            OnTurn = (_, _, _) => clock += 40,
            OnWorked = (time, starts) => passes.Add((time, starts))
        };
        foreach (var name in new[] { "first", "second", "third" })
            store.AdmitFoundationStart("acme", new Message(name, InstanceRef.In(0, name), Kinds.Start,
                Start: new(actor.Type, "seed", Creation: new(1, 0, name)), TargetCreation: 1));
        await store.AddAsync(new Message("note", InstanceRef.In(0, "noted"), "note", Json.Write(1), Start: Noted.Spec));

        await using var worker = new Worker("start-brake", 0, store, router, options);
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        await Passes();
        check(store.Instances.Count == 4 && passes.Sum(pass => pass.Starts) == 3 && passes.Sum(pass => pass.Time.TotalMilliseconds) == 160,
            "an owner tells after a pass how long it took and how many stored starts it began, which leaves out other messages");

        var told = passes.Count;
        await Passes();
        check(passes.Count > told && passes.Skip(told).All(pass => pass is { Starts: 0, Time.Ticks: 0 }), "it tells of a start once");

        async Task Passes()
        {
            for (var pass = 0; pass < 4; pass++)
            {
                await owner.WokenAsync(null);
                await owner.RunAsync();
            }
        }
    }

    private sealed class Noted : Model<List<int>>
    {
        internal static readonly StartSpec Spec = new("start-brake", "noted");
        public override string Key => Spec.Model;

        protected override void Turn(ITurn turn, List<int> state) => state.AddRange(turn.Inbox.Select(input => input.Read<int>()));
    }

    private sealed class Started : Contract.IActorType
    {
        public string Type => "start-brake-probe";
        public bool Withholds(Contract.ActorHeader header) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token) => throw new NotSupportedException();

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            turn.State = "\"ready\"";
            return ValueTask.CompletedTask;
        }
    }

    private static StartBrake New(Clock? clock = null) => new(StartBrakeOptions.Default, clock ?? new Clock());

    /// <summary>A host whose owner "a" begins <paramref name="perSecond"/> starts in a second, with none left waiting.</summary>
    private static StartBrake Paced(int perSecond, Clock? clock = null)
    {
        var brake = New(clock);
        brake.Refresh("a", Left, perSecond);
        brake.Worked("a", Second, perSecond);
        return brake;
    }

    /// <summary>A clock that stands still until a check moves it.</summary>
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        internal void Advance(TimeSpan time) => _ticks += time.Ticks;
    }

    /// <summary>How long a start would wait on a host that is behind, in milliseconds.</summary>
    private static int Wait(StartBrake brake) => brake.ToPublish("a") ?? throw new InvalidOperationException("The wait is published already.");
}
