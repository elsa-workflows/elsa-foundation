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
    public abstract Task MayEnd { set; }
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

    public ValueTask DisposeAsync() => owner.DisposeAsync();
}

/// <summary>Activates the same owner used to accept a qualified result.</summary>
public sealed class JobOwner : IAsyncDisposable
{
    private readonly Func<Core.IActorType, Core.IActorType, Worker> _create;
    private readonly Func<Worker, WorkerJobGrant, JobFinished?, TimeSpan, Task<WorkerResultDisposition>> _accept;
    private IScopeActivation? _activation;
    private Worker? _worker;

    internal JobOwner(IWorkerAssignmentStore store, Func<Core.IActorType, Core.IActorType, Worker> create,
        Func<Worker, WorkerJobGrant, JobFinished?, TimeSpan, Task<WorkerResultDisposition>> accept) =>
        (Store, _create, _accept) = (store, create, accept);

    internal IWorkerAssignmentStore Store { get; }
    internal Task<WorkerResultDisposition> Accept(WorkerJobGrant grant, JobFinished? result, TimeSpan retention) =>
        _accept(_worker!, grant, result, retention);

    public async Task RunAsync(Core.IActorType primary, Core.IActorType auxiliary)
    {
        if (_activation is null)
        {
            _worker = _create(primary, auxiliary);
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
