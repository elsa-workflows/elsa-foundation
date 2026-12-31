using Elsa.Actors.Core;
using Elsa.Actors.Jobs;
using Message = Elsa.Actors.Core.Message;
using JobFinished = Elsa.Actors.Durable.JobFinished;

namespace Elsa.Actors.Persistence.Conformance;

/// <summary>Drives a worker and observes the host's jobs without exporting grants or the assignment transaction.</summary>
public abstract class JobHost(JobOwner owner) : IAsyncDisposable
{
    internal IWorkerAssignmentStore JobStore => owner.Store;
    internal WorkerJobs Jobs { get; } = new(owner.Store, issuer: null);
    public abstract string EndKind { get; }
    public abstract string ChildKind { get; }
    public abstract string JobKind { get; }
    /// <summary>The key of a job that may take two seconds.</summary>
    public abstract string ShortJob { get; }
    /// <summary>What a turn waits for that ends its actor or takes the result of a job.</summary>
    public abstract Task Gate { set; }
    public abstract Task<Admission> StartJobActorAsync(string operation);
    public abstract Task SendStopAsync(Admission actor, string id, string kind);
    public abstract Task ControlAsync(Admission actor, string operation, string kind);
    public abstract Task TellAsync(Admission actor, string id, string kind, string? payload = null);
    public abstract IReadOnlyList<Message> ReceivedBy(Admission actor);
    public abstract Task<ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token);
    public abstract Task RunUntilAsync(Func<bool> done);
    public abstract Task RunUntilAsync(Func<Task<bool>> done);
    public abstract Task RunAsync();

    /// <summary>Has the owner accept the result of a job. Null stands for the result that the worker saved.</summary>
    /// <param name="receiptRetention">How long the store remembers that it accepted the result.</param>
    internal async Task<WorkerResultDisposition> AcceptAsync(WorkerJobGrant grant, JobFinished? result = null, TimeSpan? receiptRetention = null)
    {
        await RunAsync();
        var accepted = owner.Accept(grant, result, receiptRetention ?? TimeSpan.FromMinutes(5));
        await RunUntilAsync(() => accepted.IsCompleted);
        return await accepted;
    }

    /// <summary>What the owner gives the jobs to that its commits create. Set it before the owner runs.</summary>
    internal IJobStarter Starter { set => owner.Starter = value; }

    /// <summary>Gives the owner a result in memory, without running it.</summary>
    internal Task<bool> HandIn(WorkerJobGrant grant, JobFinished result) => owner.HandIn(grant, result);

    /// <summary>Gives the owner a result in memory. False when the workflow doesn't take it from there.</summary>
    internal async Task<bool> HandInAsync(WorkerJobGrant grant, JobFinished result)
    {
        await RunAsync();
        var taken = HandIn(grant, result);
        await RunUntilAsync(() => taken.IsCompleted);
        return await taken;
    }

    public ValueTask DisposeAsync() => owner.DisposeAsync();
}

/// <summary>Activates the same owner used to accept a qualified result.</summary>
public sealed class JobOwner : IAsyncDisposable
{
    private readonly Func<Core.IActorType, Core.IActorType, IJobStarter?, Worker> _create;
    private readonly Func<Worker, WorkerJobGrant, JobFinished?, TimeSpan, Task<WorkerResultDisposition>> _accept;
    private readonly Func<Worker, WorkerJobGrant, JobFinished, Task<bool>> _handIn;
    private IScopeActivation? _activation;
    private Worker? _worker;

    internal JobOwner(IWorkerAssignmentStore store, Func<Core.IActorType, Core.IActorType, IJobStarter?, Worker> create,
        Func<Worker, WorkerJobGrant, JobFinished?, TimeSpan, Task<WorkerResultDisposition>> accept,
        Func<Worker, WorkerJobGrant, JobFinished, Task<bool>> handIn) =>
        (Store, _create, _accept, _handIn) = (store, create, accept, handIn);

    internal IWorkerAssignmentStore Store { get; }
    internal IJobStarter? Starter { private get; set; }
    internal Task<WorkerResultDisposition> Accept(WorkerJobGrant grant, JobFinished? result, TimeSpan retention) =>
        _accept(_worker!, grant, result, retention);
    internal Task<bool> HandIn(WorkerJobGrant grant, JobFinished result) => _handIn(_worker!, grant, result);

    public async Task RunAsync(Core.IActorType primary, Core.IActorType auxiliary)
    {
        if (_activation is null)
        {
            _worker = _create(primary, auxiliary, Starter);
            _activation = await new DurableHost([_worker]).ActivateAsync(0) ?? throw new ConformanceException("the owner could not take its partition");
        }
        await _activation.WokenAsync(null);
        await _activation.RunAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_activation is not null) await _activation.DisposeAsync();
    }
}
