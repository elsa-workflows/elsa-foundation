using Elsa.Actors.Testing.InMemory;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Simulation;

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
        Refusals(check);
        Publication(check);
        await Owner(check);
    }

    private static void Pace(Action<bool, string> check)
    {
        var brake = New();
        brake.Counted("a", Left, 100_000);
        check(!brake.IsBehind(), "a host that has not measured its pace is not behind, whatever waits for it");
        brake.Worked("a", Second / 2, 5);
        check(!brake.IsBehind(), "half a second of work is no measurement");

        var idle = New();
        idle.Counted("a", Left, 0);
        idle.Worked("a", Second, 10);
        idle.Counted("a", Left, 1_000);
        check(!idle.IsBehind(), "work on starts that did not wait says nothing about the pace");

        brake = Paced(100);
        brake.Counted("a", Left, 1_000);
        check(Wait(brake) == 10_000, "the wait is what waits, divided by what an owner begins in a second of work");
        brake.Worked("a", Second / 2, 100);
        brake.Worked("a", Second / 2, 100);
        check(Wait(brake) == 4_000, "passes add up to a measurement, and a faster pace is believed at once");
        brake.Counted("a", Left, 1_500);
        brake.Worked("a", Second, 100);
        check(Wait(brake) == 9_333, "a slower pace is believed by half");

        var late = Paced(100);
        late.Counted("a", Left, 600);
        late.Worked("a", TimeSpan.Zero, 200);
        check(Wait(late) == 4_000, "starts that an owner tells of without time, from a commit outside a pass, no longer wait");
        late.Worked("a", Second, 100);
        check(Wait(late) == 0, "and they count for the pace with the time that the owner tells next");

        var quiet = Paced(100);
        quiet.Counted("a", Left, 0);
        quiet.Worked("a", TimeSpan.FromMinutes(1), 0);
        quiet.Counted("a", Left, 500);
        check(quiet.IsBehind(), "a quiet host keeps the pace that it measured last");
    }

    private static void Levels(Action<bool, string> check)
    {
        var changes = new List<(bool Behind, TimeSpan Wait)>();
        var brake = Paced(100);
        brake.Changed = (_, behind, wait) => changes.Add((behind, wait));
        brake.Counted("a", Left, 499);
        check(!brake.IsBehind(), "a wait under the upper level leaves the host as it was");
        brake.Counted("a", Left, 500);
        check(brake.IsBehind() && changes is [(true, var wait)] && wait == 5 * Second, "at the upper level the host is behind, and says so once");
        brake.Counted("a", Left, 201);
        check(brake.IsBehind() && changes.Count == 1, "between the levels a host that is behind stays behind");
        brake.Counted("a", Left, 200);
        check(!brake.IsBehind() && changes is [_, (false, _)], "at the lower level the host has caught up, and says so once");
        brake.Counted("a", Left, 499);
        check(!brake.IsBehind() && changes.Count == 2, "between the levels a host that has caught up stays so");

        var slow = Paced(1);
        slow.Counted("a", Left, 63);
        check(!slow.IsBehind(), "63 waiting starts never make a host behind");
        slow.Counted("a", Left, 64);
        check(slow.IsBehind(), "64 waiting starts can");
        slow.Counted("a", Left, 3);
        check(slow.IsBehind(), "a slow host that is behind stays behind with fewer than 64 waiting, until the wait is short");
        slow.Counted("a", Left, 2);
        check(!slow.IsBehind(), "and has caught up at the lower level");
    }

    private static void Silence(Action<bool, string> check)
    {
        var clock = new Clock();
        var brake = New(clock);
        brake.Counted("a", Left, 1_000);
        clock.Advance(4 * Second);
        brake.Accepted(0);
        check(!brake.IsBehind(), "a host without a pace is not behind while its owner has told nothing for 4 seconds");
        clock.Advance(Second);
        brake.Counted("a", Left, 1_000);
        check(Wait(brake) == 5_000, "it is behind once an owner that starts wait for has told nothing for 5 seconds, whatever the store counts");
        brake.Worked("a", 5 * Second, 100);
        check(Wait(brake) == 45_000, "when the owner tells again, the pace that it showed decides");

        brake = Paced(100, clock);
        clock.Advance(TimeSpan.FromHours(1));
        brake.Counted("a", Left, 64);
        check(!brake.IsBehind(), "an owner is silent from when starts began to wait for it, not from its last pass");
        clock.Advance(5 * Second);
        brake.Counted("b", Right, 1);
        check(brake.IsBehind(), "which makes a host with a pace behind too, whatever its other owners do");
        brake.Worked("a", Second / 100, 0);
        check(!brake.IsBehind(), "the host has caught up when the owner tells again and few starts wait");

        brake.Worked("a", Second, 64);
        brake.Worked("b", Second, 1);
        clock.Advance(TimeSpan.FromHours(1));
        for (var start = 0; start < 64; start++) brake.Accepted(0);
        check(!brake.IsBehind(), "nor from before the first start that the host accepted for it");
        brake.Worked("a", Second, 64);
        brake.Counted("b", Right, 64);
        clock.Advance(TimeSpan.FromHours(1));
        brake.Worked("b", Second / 100, 0);
        check(!brake.IsBehind(), "an owner that no start waits for is not silent");

        clock.Advance(TimeSpan.FromHours(1));
        brake.Counted("b", Right, 0);
        brake.Counted("a", Left, 63);
        clock.Advance(TimeSpan.FromHours(1));
        brake.Counted("b", Right, 0);
        check(!brake.IsBehind(), "63 starts never make a host behind, however long they wait");
    }

    private static void Count(Action<bool, string> check)
    {
        var brake = Paced(100);
        brake.Counted("a", Left, 0);
        for (var start = 0; start < 1_000; start++) brake.Accepted(2);
        check(!brake.IsBehind(), "a start stored for another host's owner does not count");
        for (var start = 0; start < 499; start++) brake.Accepted(start % 2);
        check(!brake.IsBehind(), "499 stored starts are under the upper level at 100 a second");
        brake.Accepted(0);
        check(brake.IsBehind(), "the 500th stored start reaches it");
        brake.Worked("a", Second / 10, 300);
        check(!brake.IsBehind(), "the starts that an owner begins no longer wait");

        brake.Counted("a", Left, 10);
        brake.Worked("a", Second / 10, 50);
        for (var start = 0; start < 499; start++) brake.Accepted(0);
        var before = brake.IsBehind();
        brake.Accepted(0);
        check(!before && brake.IsBehind(), "an owner that begins more starts than the host knew of leaves none waiting, not fewer than none");

        brake.Counted("a", Left, 0);
        check(!brake.IsBehind(), "the store's count at a heartbeat replaces the host's own");
    }

    private static void Hosts(Action<bool, string> check)
    {
        var brake = Paced(100);
        brake.Counted("b", Right, 100);
        brake.Worked("b", Second, 100);
        check(string.Join(' ', brake.LocalNodes) == "a b", "the brake knows the owners of its host");
        brake.Elsewhere(new HashSet<int>(), 6);
        brake.Counted("a", Left, 600);
        brake.Counted("b", Right, 399);
        check(!brake.IsBehind() && !brake.IsBehindAt(0), "999 starts wait under 5 seconds for two owners that begin 100 a second each");
        brake.Counted("b", Right, 400);
        check(brake.IsBehind() && brake.IsBehindAt(0) && brake.IsBehindAt(2), "the owners of a host are behind together");
        check(!brake.IsBehindAt(4), "a partition of a host that keeps up stays open");
        check(!brake.IsBehindEverywhere(), "so a start still has somewhere to go");

        brake.Elsewhere(new HashSet<int> { 4 }, 6);
        check(brake.IsBehindAt(4) && !brake.IsBehindAt(5) && !brake.IsBehindEverywhere(),
            "a partition of another host that is behind is closed, and one without an owner is not");
        brake.Elsewhere(new HashSet<int> { 4, 5 }, 6);
        check(brake.IsBehindEverywhere(), "a start has nowhere to go once every partition has an owner on a host that is behind");
        brake.Counted("a", Left, 0);
        brake.Counted("b", Right, 0);
        check(!brake.IsBehindAt(0) && brake.IsBehindAt(4) && !brake.IsBehindEverywhere(), "this host has caught up while the other is still behind");

        var handover = Paced(100);
        handover.Counted("a", Left, 1_000);
        handover.Elsewhere(new HashSet<int> { 0, 1 }, 3);
        check(handover.IsBehind() && !handover.IsBehindEverywhere(),
            "a partition that both reads name, after it changed hands, counts once: the third partition is open, so a start has somewhere to go");
        handover.Elsewhere(new HashSet<int> { 1, 2 }, 3);
        check(handover.IsBehindEverywhere(), "and with the third behind too it has not");

        var order = New();
        order.Elsewhere(new HashSet<int> { 2, 3 }, 4);
        order.Counted("a", Left, 100);
        order.Worked("a", Second, 100);
        order.Counted("a", Left, 1_000);
        check(order.IsBehind() && order.IsBehindEverywhere(), "what an owner holds counts from its own heartbeat on, also when the read of the other hosts came first");

        check(!New().IsBehindEverywhere(), "a host that has heard nothing from the store yet refuses nothing");

        var moved = Paced(100);
        moved.Counted("a", new HashSet<int>(), 0);
        moved.Counted("b", Right, 100_000);
        check(!moved.IsBehind(), "the pace of an owner that holds no partition any more does not count for its host");
    }

    private static void Refusals(Action<bool, string> check)
    {
        var brake = Paced(100);
        brake.Elsewhere(new HashSet<int> { 4 }, 6);
        check(Refusal(() => brake.RequireRoom()) is null && Refusal(() => brake.RequireRoomHere()) is null && Refusal(() => brake.RequireRoomAt(0)) is null,
            "a host that keeps up refuses no start");
        check(Refusal(() => brake.RequireRoomAt(4)) is { Reason: ActorCore.RefusalReason.NodeBusy, RetryAfter: var retry } && retry == Second,
            "a start for a partition of a host that is behind is refused as NodeBusy, to try again in a second");
        brake.Counted("a", Left, 500);
        check(Refusal(() => brake.RequireRoomHere()) is not null && Refusal(() => brake.RequireRoomAt(1)) is not null,
            "a host that is behind refuses a start that would run in its memory, and one for its own partitions");
        check(Refusal(() => brake.RequireRoom()) is null && Refusal(() => brake.RequireRoomAt(5)) is null,
            "it takes a start on arrival while a partition is open, and one that goes to an open partition");
        brake.Elsewhere(new HashSet<int> { 2, 3, 4, 5 }, 6);
        check(Refusal(() => brake.RequireRoom()) is not null, "a start is refused on arrival once no partition is open");

        static ActorCore.Admission? Refusal(Action require)
        {
            try { require(); return null; }
            catch (RootAdmissionRefused refused) { return refused.Admission; }
        }
    }

    private static void Publication(Action<bool, string> check)
    {
        var brake = Paced(100);
        check(brake.ToPublish("a") == 0, "an owner's first heartbeat clears what an earlier process left in the store");
        brake.Published("a", 0);
        check(brake.ToPublish("a") is null, "nothing is written while the store holds what the host knows");
        brake.Counted("a", Left, 700);
        check(brake.ToPublish("a") == 7_000 && brake.ToPublish("b") == 7_000, "every owner of a host that is behind publishes the host's wait");
        brake.Published("a", 7_000);
        brake.Counted("a", Left, 300);
        check(brake.ToPublish("a") == 3_000, "a wait that changed is published again");
        brake.Published("a", 3_000);
        brake.Counted("a", Left, 100);
        check(brake.ToPublish("a") == 0, "a host that has caught up publishes that");

        var lost = Paced(100);
        lost.Published("a", 0);
        lost.Counted("a", Left, 700);
        check(lost.ToPublish("a") == 7_000, "a host that falls behind asks for a write");
        lost.Counted("a", Left, 0);
        check(lost.ToPublish("a") == 0, "a write whose outcome nobody learned is made again, also when the host is back at what the store held before");

        var slow = New();
        slow.Counted("a", Left, 1);
        slow.Worked("a", TimeSpan.FromDays(1), 1);      // an owner that begins one start in a day
        slow.Counted("a", Left, int.MaxValue);
        check(slow.ToPublish("a") == int.MaxValue, "a wait that is longer than the store can hold is published as the longest that it can");
    }

    /// <summary>What an owner tells the brake of its work.</summary>
    private static async Task Owner(Action<bool, string> check)
    {
        var clock = 0L;
        CancellationTokenSource? cut = null;    // set to end a pass after its turn
        var store = new InMemoryStore(1, () => 1_701_700_000_000);
        var passes = new List<List<(TimeSpan Time, int Starts, int Stored)>> { new() };     // what the owner told in each pass, and what the store held then
        var actor = new Started();
        var router = new ActorTypeRouter(new WorkflowInstance([new Noted()]), new Dictionary<string, IActorType> { [actor.Type] = new ActorAdapter(store, actor) });
        var options = new WorkerOptions
        {
            Monotonic = () => clock,
            OnTurn = (_, _, _) =>
            {
                clock += 40;
                cut?.Cancel();
            },
            OnWorked = (time, starts) =>
            {
                passes[^1].Add((time, starts, store.Instances.Count));
                clock += 5;     // the pass goes on after each word
            }
        };
        foreach (var name in new[] { "first", "second", "third" })
            store.AdmitFoundationStart("acme", new Message(name, InstanceRef.In(0, name), Kinds.Start,
                Start: new(actor.Type, "seed", Creation: new(1, 0, name)), TargetCreation: 1));
        await store.AddAsync(new Message("note", InstanceRef.In(0, "noted"), "note", Json.Write(1), Start: Noted.Spec));
        store.Messages.Values.Single(row => row.Message.Id == "third").Attempts = 1;    // an owner that was lost had tried it

        await using var worker = new Worker("start-brake", 0, store, router, options);
        await using var owner = (await new DurableHost([worker]).ActivateAsync(0))!;
        await Passes();
        var told = passes.SelectMany(pass => pass).ToList();
        var landings = told.Count(report => report.Starts > 0);
        check(store.Instances.Count == 4 && told.Sum(report => report.Time.TotalMilliseconds) == 160 + 5 * landings,
            "an owner tells how long its passes took, each stretch once: the turns, and what the pass did after a commit landed");
        check(told.Sum(report => report.Starts) == 2,
            "and how many stored starts it began: not other messages, and not a start that was tried before, which the store's count leaves out too");
        check(landings > 0 && told.TrueForAll(report => report.Stored >= report.Starts) && passes.TrueForAll(pass => pass is [] or [.., { Starts: 0 }]),
            "it tells of a start when the commit that began it has landed and before the pass ends: a count that the store takes after that is not lowered again");
        check(told.Where(report => report.Starts > 0).All(report => report.Time > TimeSpan.Zero),
            "with the time that it took to begin them: the pace is starts over their own time, also when the last waiting start is begun before the pass ends");

        var before = passes.Count;
        await Passes();
        var later = passes.Skip(before).SelectMany(pass => pass).ToList();
        check(later.Count > 0 && later.TrueForAll(report => report is { Starts: 0, Time.Ticks: 0 }), "it tells of a start once");

        before = passes.Count;
        await store.AddAsync(new Message("again", InstanceRef.In(0, "noted"), "note", Json.Write(2), Start: Noted.Spec));
        await Passes();
        check(passes.Skip(before).SelectMany(pass => pass).Sum(report => report.Time.TotalMilliseconds) == 40,
            "a commit that began no start keeps none of the pass's time back");

        // The token ends the next pass after its turn and before its commit. The owner then stands idle, and its release commits the turn.
        using var stop = new CancellationTokenSource();
        cut = stop;
        store.AdmitFoundationStart("acme", new Message("late", InstanceRef.In(0, "late"), Kinds.Start,
            Start: new(actor.Type, "seed", Creation: new(1, 0, "late")), TargetCreation: 1));
        while (!stop.IsCancellationRequested)
        {
            passes.Add([]);
            await owner.WokenAsync(null);
            await owner.RunAsync(stop.Token);
        }
        var cutShort = passes[^1];
        passes.Add([]);
        clock += 3_000;
        await owner.DisposeAsync();
        check(cutShort is [{ Starts: 0, Time.TotalMilliseconds: 40 }] && passes[^1] is [{ Starts: 1, Time.Ticks: 0 }],
            "a commit that lands outside a pass tells of its start without time: the pass that ran the turn told of it, and the owner did not work in between");

        async Task Passes()
        {
            for (var pass = 0; pass < 4; pass++)
            {
                await owner.WokenAsync(null);
                await owner.RunAsync();
                passes.Add([]);
            }
        }
    }

    private sealed class Noted : Model<List<int>>
    {
        internal static readonly StartSpec Spec = new("start-brake", "noted");
        public override string Key => Spec.Model;

        protected override void Turn(ITurn turn, List<int> state) => state.AddRange(turn.Inbox.Select(input => input.Read<int>()));
    }

    private sealed class Started : ActorCore.IActorType
    {
        public string Type => "start-brake-probe";
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => throw new NotSupportedException();

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            turn.State = "\"ready\"";
            return ValueTask.CompletedTask;
        }
    }

    private static StartBrake New(Clock? clock = null) => new(clock ?? new Clock());

    /// <summary>A host whose owner "a" begins <paramref name="perSecond"/> starts in a second, with none left waiting.</summary>
    private static StartBrake Paced(int perSecond, Clock? clock = null)
    {
        var brake = New(clock);
        brake.Counted("a", Left, perSecond);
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
