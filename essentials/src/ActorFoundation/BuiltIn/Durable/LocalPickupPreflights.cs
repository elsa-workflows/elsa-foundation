using Kernel.Foundation.Contracts;
using ContractActor = Kernel.Foundation.Contracts.IActorType;

namespace Kernel.Durable;

// Proposed compile-time boundary for the isolated host qualification.
public sealed class LocalPickupPreflights
{
    private readonly Func<string, string, bool> _sharesJobOrigin;
    private readonly Func<string, string?, CancellationToken, ValueTask<bool>> _canRouteDetached;
    private readonly Func<string, string, string?, CancellationToken, ValueTask<ContractActor?>> _bindHost;
    private readonly int _hostCapacity;
    private readonly SemaphoreSlim _hostSlots;
    private readonly int _workflowCapacity;
    private readonly Func<PublishedPickupCandidate, CancellationToken, ValueTask<bool>> _canRoutePublished;
    private readonly Func<ManagedPickupCandidate, ManagedScheduleIdentity?> _readManagedSchedule;

    public LocalPickupPreflights(Func<PublishedPickupCandidate, CancellationToken, ValueTask<bool>> canRoutePublished,
        Func<ManagedPickupCandidate, ManagedScheduleIdentity?> readManagedSchedule, int hostCapacity, int workflowCapacity,
        Func<string, string, bool> sharesJobOrigin,
        Func<string, string?, CancellationToken, ValueTask<bool>> canRouteDetached,
        Func<string, string, string?, CancellationToken, ValueTask<ContractActor?>> bindHost)
    {
        ArgumentNullException.ThrowIfNull(canRoutePublished);
        ArgumentNullException.ThrowIfNull(readManagedSchedule);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(hostCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workflowCapacity);
        _sharesJobOrigin = sharesJobOrigin ?? throw new ArgumentNullException(nameof(sharesJobOrigin));
        _canRouteDetached = canRouteDetached ?? throw new ArgumentNullException(nameof(canRouteDetached));
        _bindHost = bindHost ?? throw new ArgumentNullException(nameof(bindHost));
        _hostCapacity = hostCapacity;
        _hostSlots = new SemaphoreSlim(hostCapacity, hostCapacity);
        _workflowCapacity = workflowCapacity;
        _canRoutePublished = canRoutePublished;
        _readManagedSchedule = readManagedSchedule;
    }

    internal QualifiedWorkerPickup BindOwner(BoundScope scope, ContractActor actor, ContractActor? managedActor,
        string registeredActorType, string registeredManagedType, BoundScope? publisher,
        Func<WorkerJobIdentity, ActorRef, ManagedScheduleIdentity, CancellationToken, ValueTask<bool>> matchesSchedule,
        QualifiedWorkerPickup.TenantMaintenance? maintenance = null)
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
            localConcurrency: _hostCapacity, originLimit: _workflowCapacity)
        {
            SharesJobOrigin = _sharesJobOrigin, HostSlots = _hostSlots, BindHost = BindHostAsync, SharedMaintenance = maintenance
        };

        ValueTask<ContractActor?> BindHostAsync(QueuedWorkerDispatch dispatch, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var job = dispatch.Queued.Job;
            return job.Tenant == scope.Tenant && job.Creation == 1 && job.Generation >= 0 &&
                dispatch.Model == publishedModel && dispatch.Binding.Model == dispatch.Model &&
                dispatch.Binding.Parent is null && dispatch.Binding.Generated is null &&
                dispatch.DetachedOrigin is null && dispatch.Executable is null
                ? _bindHost(job.Key, dispatch.Binding.TypeData, dispatch.Arguments, token)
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
                    dispatch.Binding.Generated is null && _sharesJobOrigin(dispatch.Model, dispatch.Binding.TypeData)
                    ? _canRouteDetached(job.Key, dispatch.Arguments, token) : ValueTask.FromResult(false);

            if (dispatch.Binding.Generated is not null)
            {
                // A generated child keeps its exact selection in its committed header and ticket.
                // The workflow reader checks those selections against this committed artifact label.
                var childPin = dispatch.Binding.Labels.SingleOrDefault(label => label.Key == "executable").Value;
                return dispatch.Model == publishedModel && dispatch.Executable is null && !string.IsNullOrEmpty(childPin) &&
                    !_sharesJobOrigin(dispatch.Model, dispatch.Binding.TypeData)
                    ? _canRoutePublished(new(childPin, job.Key, dispatch.Binding.TypeData, dispatch.Arguments) { Generated = true }, token)
                    : ValueTask.FromResult(false);
            }

            if (dispatch.Executable is { } pin)
                return dispatch.Model == publishedModel
                    ? _canRoutePublished(new(pin, job.Key, dispatch.Binding.TypeData, dispatch.Arguments), token)
                    : ValueTask.FromResult(false);

            if (managedModel is null || dispatch.Model != managedModel || dispatch.CommittedState is not { } state)
                return ValueTask.FromResult(false);

            var reference = new ActorRef(dispatch.Binding.Reference);
            return _readManagedSchedule(new(job.Tenant, reference, job.Key, dispatch.Arguments, dispatch.Deadline, state)) is { } schedule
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
