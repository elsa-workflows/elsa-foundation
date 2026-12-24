using Kernel.Foundation.Contracts;
using ContractActor = Kernel.Foundation.Contracts.IActorType;

namespace Kernel.Durable;

/// <summary>Host routing and concurrency limits shared by its local job owners.</summary>
public abstract class LocalWorkerPolicy
{
    private readonly int _hostCapacity;
    private readonly SemaphoreSlim _hostSlots;
    private readonly int _workflowCapacity;

    protected LocalWorkerPolicy(int hostCapacity, int workflowCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hostCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workflowCapacity);
        _hostCapacity = hostCapacity;
        _hostSlots = new SemaphoreSlim(hostCapacity, hostCapacity);
        _workflowCapacity = workflowCapacity;
    }

    protected abstract bool SharesJobOrigin(string model, string typeData);
    protected abstract ValueTask<bool> CanRouteDetachedAsync(string key, string? arguments, CancellationToken token);
    protected abstract ValueTask<bool> CanRoutePublishedAsync(PublishedPickupCandidate candidate, CancellationToken token);
    protected abstract ManagedScheduleIdentity? ReadManagedSchedule(ManagedPickupCandidate candidate);
    protected abstract ValueTask<ContractActor?> BindActorAsync(string key, string typeData, string? arguments, CancellationToken token);

    internal QualifiedWorkerPickup BindOwner(BoundScope scope, ContractActor actor, ContractActor? managedActor,
        string registeredActorType, string registeredManagedType, BoundScope? publisher,
        Func<WorkerJobIdentity, ActorRef, ManagedScheduleIdentity, CancellationToken, ValueTask<bool>> matchesSchedule)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(actor);
        var publishedModel = actor.Type;
        var managedModel = managedActor?.Type;
        if (publishedModel != registeredActorType || (managedActor is not null && managedModel != registeredManagedType))
            throw new ArgumentException("The selected actors must match the dedicated store registrations.");
        if (publisher is not null && publisher.Tenant != scope.Tenant)
            throw new ArgumentException("The dedicated owner must use the configured publisher tenant.", nameof(scope));

        return new(scope.Tenant, RouteAsync, unpinnedModel: managedModel, attachedModel: publishedModel, hostModel: publishedModel,
            localConcurrency: _hostCapacity, originLimit: _workflowCapacity) { SharesJobOrigin = SharesJobOrigin, HostSlots = _hostSlots, BindHost = BindHostAsync };

        ValueTask<ContractActor?> BindHostAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var job = dispatch.Queued.Job;
            return job.Tenant == scope.Tenant && job.Creation == 1 && job.Generation >= 0 &&
                dispatch.Model == publishedModel && dispatch.Binding.Model == dispatch.Model &&
                dispatch.Binding.Parent is null && dispatch.Binding.Generated is null &&
                dispatch.DetachedOrigin is null && dispatch.Executable is null
                ? BindActorAsync(job.Key, dispatch.Binding.TypeData, dispatch.Arguments, token)
                : ValueTask.FromResult<ContractActor?>(null);
        }

        ValueTask<bool> RouteAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var job = dispatch.Queued.Job;
            if (job.Tenant != scope.Tenant || job.Creation != 1 || job.Generation < 0 || dispatch.Binding.Model != dispatch.Model)
                return ValueTask.FromResult(false);

            if (dispatch.DetachedOrigin is not null)
                return dispatch.Model == publishedModel && dispatch.Executable is null && dispatch.Binding.Parent is null &&
                    dispatch.Binding.Generated is null && SharesJobOrigin(dispatch.Model, dispatch.Binding.TypeData)
                    ? CanRouteDetachedAsync(job.Key, dispatch.Arguments, token) : ValueTask.FromResult(false);

            if (dispatch.Binding.Generated is not null)
            {
                // A generated child keeps its exact selection in its committed header and ticket.
                // The workflow reader checks those selections against this committed artifact label.
                var childPin = dispatch.Binding.Labels.SingleOrDefault(label => label.Key == "executable").Value;
                return dispatch.Model == publishedModel && dispatch.Executable is null && !string.IsNullOrEmpty(childPin) &&
                    !SharesJobOrigin(dispatch.Model, dispatch.Binding.TypeData)
                    ? CanRoutePublishedAsync(new(childPin, job.Key, dispatch.Binding.TypeData, dispatch.Arguments) { Generated = true }, token)
                    : ValueTask.FromResult(false);
            }

            if (dispatch.Executable is { } pin)
                return dispatch.Model == publishedModel
                    ? CanRoutePublishedAsync(new(pin, job.Key, dispatch.Binding.TypeData, dispatch.Arguments), token)
                    : ValueTask.FromResult(false);

            if (managedModel is null || dispatch.Model != managedModel || dispatch.CommittedState is not { } state)
                return ValueTask.FromResult(false);

            var reference = new ActorRef(dispatch.Binding.Reference);
            return ReadManagedSchedule(new(job.Tenant, reference, job.Key, dispatch.Arguments, dispatch.Deadline, state)) is { } schedule
                ? matchesSchedule(job, reference, schedule, token)
                : ValueTask.FromResult(false);
        }
    }
}

public readonly record struct PublishedPickupCandidate(string Pin, string Key, string TypeData, string? Arguments)
{
    // Only the verified child birth path may supply a generated start.
    public bool Generated { get; internal init; }
}

// Only the selected managed reader receives this candidate's state.
public readonly record struct ManagedPickupCandidate(string Tenant, ActorRef Reference, string Key, string? Arguments,
    long Deadline, string CommittedState);

public readonly record struct ManagedScheduleIdentity(string Definition, string ScheduleKey);
