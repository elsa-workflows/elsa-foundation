namespace Elsa.Actors.Simulation;

/// <summary>Drives a real worker and its lease without publishing worker internals.</summary>
public sealed class SimulatedOwner(string node, int partition, IWorkerStore store, BoundActor actor, OwnerSettings? settings = null) : IAsyncDisposable
{
    internal Worker Worker { get; } = new(node, partition, store, actor.Actor, settings?.Options);
    public int Partition => Worker.Partition;
    public long Now => Worker.Now;
    public long Evicted => Worker.Evicted;
    public int CallerCount => Worker.Callers.Count();
    public bool NeedsFlush => Worker.NeedsFlush;
    public bool HasReadyTurn => Worker.Ready.Any();
    public IEnumerable<(string Id, InstanceRow? Row, string? State, bool Busy)> Instances => Worker.Instances;
    public IEnumerable<InboxKey> MessageIds => Worker.Messages.Select(m => m.Id);
    public bool Post(Message message, bool fresh = false, object? ambient = null) => Worker.Post(message, fresh, ambient);
    public bool Owns => Worker.Owns;
    public long Epoch => Worker.Epoch;
    public long Position => Worker.Position;
    public string Node => Worker.Node;
    public IReadOnlyList<PartitionFence> Fences => Worker.Fences;
    public ValueTask DisposeAsync() => Worker.DisposeAsync();
    public Task TakeAsync(CancellationToken token = default) => Worker.TakeAsync(token);
    public Task PollAsync() => Worker.PollAsync();
    public Task LoadAsync() => Worker.LoadAsync();
    public Task MeetAsync() => Worker.MeetAsync();
    public Task FlushAsync() => Worker.FlushAsync();
    public void RunTurn(string instance) => Worker.RunTurn(instance);
    public ValueTask WokenAsync(InstanceRef? actor, CancellationToken token = default) => Worker.WokenAsync(actor, token);
    public ValueTask<TimeSpan?> RunAsync(CancellationToken token = default) => Worker.RunAsync(token);

    public async ValueTask<SimulatedActivation?> ActivateAsync(int scope, CancellationToken token = default)
    {
        var active = await new DurableHost([Worker]).ActivateAsync(scope, token);
        return active is null ? null : new SimulatedActivation(active);
    }
}

public sealed class SimulatedActivation : IAsyncDisposable
{
    private readonly IScopeActivation _active;
    internal SimulatedActivation(IScopeActivation active) => _active = active;
    public ValueTask WokenAsync(InstanceRef? actor, CancellationToken token = default) => _active.WokenAsync(actor, token);
    public ValueTask<TimeSpan?> RunAsync(CancellationToken token = default) => _active.RunAsync(token);
    public ValueTask DisposeAsync() => _active.DisposeAsync();
}

public sealed class OwnerSettings
{
    internal WorkerOptions Options { get; private set; } = new();
    public TimeSpan Lease { init => Options = Options with { Lease = value }; }
    public int Partitions { init => Options = Options with { Partitions = value }; }
    public int PassTurnBudget { init => Options = Options with { PassTurnBudget = value }; }
    public int MaxInstances { init => Options = Options with { MaxInstances = value }; }
    public int MaxAttempts { init => Options = Options with { MaxAttempts = value }; }
    public IReplyTransport? Transport { init => Options = Options with { Transport = value }; }
    public Func<long> Monotonic { init => Options = Options with { Monotonic = value }; }
    public TaskScheduler? JobScheduler { init => Options = Options with { JobScheduler = value }; }
    public SimulationFlaw Flaws { init => Options = Options with { Flaws = (Flaw)value }; }
}
