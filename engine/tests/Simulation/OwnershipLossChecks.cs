using Elsa.Workflows.Engine.Persistence.InMemory.Testing;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Simulation;

/// <summary>
/// A worker that loses ownership tells its waiting callers "lost" through the reply transport. Between the workers of
/// one process that transport is a call, so the caller's code may call back into the worker while it resets. These
/// checks pin what such a call meets and causes. Each caller is told once, also when the call makes the worker reset
/// again. The callers of the messages and workflows it held are told by a worker that owns nothing and takes no new
/// message; only the caller of a start that was handed over in memory is told earlier, while the worker still owns.
/// </summary>
internal static class OwnershipLossChecks
{
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);

    public static async Task Run(Action<bool, string> check)
    {
        await Lose(check, "stands down", world => world.Worker.DisposeAsync().AsTask());
        await Lose(check, "finds its lease expired", async world =>
        {
            world.WorkerClock += 2 * (long)Lease.TotalMilliseconds;
            await world.Worker.RunAsync();
        });
        await Lose(check, "has its commit refused", async world =>
        {
            // The database's clock passes the lease first, so another owner takes the partition while this worker
            // still trusts its own deadline.
            world.DatabaseClock += 2 * (long)Lease.TotalMilliseconds;
            if (await world.Store.TakeAsync(0, "another-owner", Lease) is null)
                throw new InvalidOperationException("The other owner could not take the partition.");
            world.Worker.RunTurn(InstanceRef.In(0, "a").Id);
            await world.Worker.FlushAsync();
        });
        await LoseWithAStartHandedOver(check);
        await LoseWithACallerOfARunningChild(check);
        await LoseWithAJobRunning(check);
    }

    private static async Task Lose(Action<bool, string> check, string how, Func<World, Task> lose)
    {
        await using var world = await World.Start();
        world.PostWithCallers("a", "b");

        await lose(world);

        check(!world.Worker.Owns &&
            world.Callers.Told.Select(told => told.Request).Order().SequenceEqual(["request-a", "request-b"]) &&
            world.Callers.Told.All(told => told is { Error: "lost", WorkerOwned: false, WorkerTookMessage: false }),
            $"a worker that {how} tells each waiting caller once, and a caller that calls back meets a worker that owns nothing");
    }

    /// <summary>
    /// The caller of the start is told first, while the worker still owns. Its call back finds the lease expired, so
    /// the worker resets again from inside its reset, and that second reset tells the other callers.
    /// </summary>
    private static async Task LoseWithAStartHandedOver(Action<bool, string> check)
    {
        await using var world = await World.Start();
        world.PostWithCallers("a", "b");
        Contract.IIngress ingress = new InMemoryIngress(world.Store, world.Requests, "owner", inlineOwner: world.Worker);
        var start = ingress.RequestAsync(ContractScopes.Bind("loss"),
            new Contract.Target.Start(new ActorCore.StartSpec(World.Root.Type, "recipe", null, Ephemeral: true)), "handed-over",
            ActorCore.Kinds.Start, null, null, new("caller", world.DatabaseClock + 10 * (long)Lease.TotalMilliseconds, Inline: true)).AsTask();

        world.WorkerClock += 2 * (long)Lease.TotalMilliseconds;
        await world.Worker.RunAsync();

        await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(5)));     // the caller's answer arrives on another thread
        var told = world.Callers.Told;
        check(!world.Worker.Owns && start is { IsCompletedSuccessfully: true, Result.Error: "lost" } &&
            told.Count == 3 && told.All(caller => caller.Error == "lost") &&
            told.Select(caller => caller.Request).Distinct().Count() == 3 &&
            told.Count(caller => caller.Request is "request-a" or "request-b" && !caller.WorkerOwned) == 2,
            "a worker that is reset again by the caller of a start handed over in memory still tells each caller once");
    }

    /// <summary>
    /// A start that an application sends to the address of a child reaches the child only while it runs. This one is
    /// sent to a running child, so its caller waits, and the worker finds the child in the memory it had.
    /// </summary>
    private static async Task LoseWithACallerOfARunningChild(Action<bool, string> check)
    {
        await using var world = await World.Start();
        var parent = InstanceRef.In(0, "parent");
        world.Worker.Post(new("start-parent", parent, Kinds.Start,
            Start: new("parent", "p", Json.Write(new ParentInput(Children: 1, DelayMs: -1)))), fresh: true);
        for (var pass = 0; pass < 20; pass++)
        {
            await world.Worker.WokenAsync(null);
            await world.Worker.RunAsync();
        }
        var child = world.Worker.Instances.Single(instance => instance.Id != parent.Id && instance.Row is not null).Id;
        var posted = world.Worker.Post(new("to-child", new InstanceRef(child), "cancel", Start: new("child", "c", Json.Write(-1)),
            ReplyTo: ReplyTo.Of("caller", "request-child", long.MaxValue / 4)));

        await world.Worker.DisposeAsync();

        check(posted && world.Callers.Told is [{ Request: "request-child", Error: "lost", WorkerOwned: false }],
            "a worker that stands down tells the caller of a start that was sent to a running child");
    }

    /// <summary>The worker cancels the jobs that run in its process, and a job's cancellation can run the job's own code at once.</summary>
    private static async Task LoseWithAJobRunning(Action<bool, string> check)
    {
        await using var world = await World.Start();
        world.Worker.Post(new("go", InstanceRef.In(0, "runner"), "go", Json.Write("job"), Start: Runner.Spec), fresh: true);
        for (var pass = 0; pass < 20 && !world.JobBegan; pass++)
        {
            await world.Worker.WokenAsync(null);
            await world.Worker.RunAsync();
        }

        world.WorkerClock += 2 * (long)Lease.TotalMilliseconds;
        await world.Worker.RunAsync();

        check(world.JobBegan && world.WorkerOwnedWhenItsJobWasCancelled == false,
            "a worker that finds its lease expired cancels its running job as a worker that owns nothing");
    }

    private sealed class World : IAsyncDisposable
    {
        public static readonly Idle Root = new();

        public long WorkerClock = 100;
        public long DatabaseClock = 100;
        public InMemoryStore Store { get; }
        public Requests Requests { get; } = new("owner");
        public CallingBack Callers { get; }
        public Worker Worker { get; }
        public bool JobBegan { get; private set; }
        public bool? WorkerOwnedWhenItsJobWasCancelled { get; private set; }

        private World()
        {
            Store = new(1, () => DatabaseClock);
            Callers = new(Requests);
            var job = new Runner((_, cancelled) =>
            {
                cancelled.Register(() => WorkerOwnedWhenItsJobWasCancelled = Worker!.Owns);
                JobBegan = true;
                return new(new TaskCompletionSource<object?>().Task);
            });
            IActorType types = new ActorTypeRouter(new WorkflowInstance([new Counter(), new Parent(), new Child(), job]),
                new Dictionary<string, IActorType> { [Root.Type] = new ActorAdapter(Store, Root, (Requests, "owner")) });
            Worker = new("owner", 0, Store, types, new() { Lease = Lease, Monotonic = () => WorkerClock, Transport = Callers });
            Callers.Worker = Worker;
        }

        public static async Task<World> Start()
        {
            var world = new World();
            await new DurableHost([world.Worker]).ActivateAsync(0);
            await world.Worker.PollAsync();
            return world;
        }

        public void PostWithCallers(params string[] ids)
        {
            foreach (var id in ids)
                Worker.Post(new($"add-{id}", InstanceRef.In(0, id), "add", Json.Write(new Add("one")), Start: Counter.Spec,
                    ReplyTo: ReplyTo.Of("caller", $"request-{id}", long.MaxValue / 4)), fresh: true);
        }

        public ValueTask DisposeAsync() => Worker.DisposeAsync();
    }

    private sealed class CallingBack(Requests requests) : IReplyTransport
    {
        private bool _callingBack;

        public Worker? Worker { get; set; }
        public List<(string Request, string? Error, bool WorkerOwned, bool WorkerTookMessage)> Told { get; } = [];

        public void Send(string node, Reply reply)
        {
            var owned = Worker!.Owns;
            var took = false;
            if (!_callingBack)      // the call back may reset the worker, which tells more callers from in here
            {
                _callingBack = true;
                took = Worker.Post(new($"late-{Told.Count}", InstanceRef.In(0, "late"), "add", Json.Write(new Add("late"))));
                _callingBack = false;
            }
            Told.Add((reply.Request, reply.Error, owned, took));
            requests.Receive(reply);
        }
    }

    /// <summary>A workflow type that a start can be handed to in memory; it does nothing.</summary>
    private sealed class Idle : ActorCore.IActorType
    {
        public string Type => "idle";
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken cancellationToken) => default;
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken cancellationToken) => new((object?)null);
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
    }
}
