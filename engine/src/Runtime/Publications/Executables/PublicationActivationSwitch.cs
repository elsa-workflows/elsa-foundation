using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Triggers;
using static Elsa.Workflows.Runtime.Services.Executables.WorkflowActivationSwitchRules;

namespace Elsa.Workflows.Runtime.Services.Executables;

/// <summary>Commits activation slots, projections and reservations under their selected in-memory locks.</summary>
internal sealed partial class PublicationActivationSwitch : IDefaultWorkflowActivationSwitch
{
    private readonly InMemoryWorkflowActivationAuthority _authority;
    private readonly IWorkflowExecutableSourceReferenceStore _references;
    private readonly TimeProvider _timeProvider;
    private readonly IInMemoryActivationProjection[] _projections;

    public PublicationActivationSwitch(IWorkflowActivationAuthority authority,
        IWorkflowExecutableSourceReferenceStore references, TimeProvider timeProvider,
        InMemoryPublicationReservationState? reservationState,
        IPersistenceAccessContextAccessor? reservationAccess, IEnumerable<IIngressReservationPolicy> reservationPolicies,
        IWorkflowTriggerBindingStore? triggerBindingStore = null, IRecurringTriggerScheduleStore? recurringScheduleStore = null)
    {
        _reservationPolicies = RuntimeIngressReservationRules.Policies(reservationPolicies);
        _authority = authority as InMemoryWorkflowActivationAuthority ?? throw Unsupported(authority);
        _references = references ?? throw new ArgumentNullException(nameof(references));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _projections = [.. Projection(triggerBindingStore), .. Projection(recurringScheduleStore)];
        _reservationState = reservationState; _reservationAccess = reservationAccess;
        _reservationBindings = triggerBindingStore as InMemoryWorkflowTriggerBindingStore;
    }

    public async ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var source = await _references.FindAsync(WorkflowActivationReferenceIdentity.Create(request.ActivationId), cancellationToken)
            ?? throw HasNoReference(request.ActivationId);
        var transition = await LockedWithReferenceFirstAsync(
            request.ActivationId,
            () =>
            {
                var planned = _authority.PlanActivation(request);
                if (!planned.Succeeded)
                    return planned;
                var replaced = ReplacedActivation(planned);
                var reservations = PrepareReservations(planned.Slot, source);
                foreach (var projection in _projections)
                    projection.CheckSwitch(request.ActivationId, replaced);
                foreach (var projection in _projections)
                    projection.Switch(request.ActivationId, replaced);
                ApplyReservations(planned.Slot, reservations);
                return _authority.Commit(planned);
            },
            planned => planned.Succeeded);

        if (ReplacedActivation(transition) is { } replacedActivationId)
            await MoveReferenceAsync(WorkflowActivationReferenceIdentity.Create(replacedActivationId), current => RetireReplaced(current, request.UpdatedAt));
        return transition;
    }

    public async ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revert);
        var transition = revert.Transition;
        var slot = transition.Slot;
        var candidate = slot.ActiveActivationId ?? throw new ArgumentException("Only a transition that switched an activation on can be reverted.", nameof(revert));
        var replaced = ReplacedActivation(transition);
        var reservationSource = replaced is null ? null : await ReadReservationSourceAsync(replaced, cancellationToken);
        var reverted = await LockedWithReferenceFirstAsync(
            replaced,
            () =>
            {
                var planned = replaced is null
                    ? _authority.PlanDeactivation(new(slot.WorkflowDefinitionId, slot.SlotName, revert.Source, slot.Revision, revert.UpdatedAt), undo: true)
                    : _authority.PlanActivation(new(
                        slot.WorkflowDefinitionId,
                        slot.SlotName,
                        replaced,
                        transition.ReplacedSource ?? revert.Source,
                        slot.Revision,
                        revert.UpdatedAt,
                        WorkflowActivationOwnershipIntent.TakeOver));
                if (!planned.Succeeded)
                    return false;
                var reservations = PrepareReservations(planned.Slot, reservationSource);
                if (replaced is not null)
                    foreach (var projection in _projections)
                        projection.CheckSwitch(replaced, candidate);
                foreach (var projection in _projections)
                {
                    if (replaced is not null)
                        projection.Switch(replaced, candidate);
                    projection.Delete(candidate);
                }

                ApplyReservations(planned.Slot, reservations);
                _authority.Commit(planned);
                return true;
            },
            committed => committed);

        if (reverted)
            await MoveReferenceAsync(revert.Reference.SourceReferenceId, current => RetireReverted(current, revert.Reference, _timeProvider.GetUtcNow()));
        return reverted;
    }

    public async ValueTask<WorkflowActivationTransition> TryDeactivateAsync(
        WorkflowDeactivationSlotRequest request,
        IReadOnlyCollection<string> alsoServing,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(alsoServing);
        cancellationToken.ThrowIfCancellationRequested();
        var transition = Locked(() =>
        {
            var planned = _authority.PlanDeactivation(request);
            if (!planned.Succeeded)
                return planned;
            var reservations = PrepareReservations(planned.Slot, null);
            DeleteProjections([planned.ReplacedActivationId, .. alsoServing]);
            ApplyReservations(planned.Slot, reservations);
            return _authority.Commit(planned);
        });
        if (transition is { Succeeded: true, ReplacedActivationId: { } unpublished })
            await MoveReferenceAsync(WorkflowActivationReferenceIdentity.Create(unpublished), current => RetireUnpublished(current, request.UpdatedAt));
        if (transition.Succeeded)
            foreach (var other in alsoServing)
                await MoveReferenceAsync(WorkflowActivationReferenceIdentity.Create(other), current => RetireReplaced(current, request.UpdatedAt));
        return transition;
    }

    public ValueTask<bool> TryDiscardAsync(string activationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activationId);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(Locked(() =>
        {
            if (Serves(activationId))
                return false;
            DeleteProjections([activationId]);
            return true;
        }));
    }

    public async ValueTask<bool> TryRepairAsync(
        WorkflowActivationSlot slot,
        IReadOnlyCollection<string> alsoServing,
        CancellationToken cancellationToken = default)
    {
        var plan = RepairPlan(slot, alsoServing);
        cancellationToken.ThrowIfCancellationRequested();
        var reservationSource = await ReadReservationSourceAsync(slot.ActiveActivationId!, cancellationToken);
        var repaired = await LockedWithReferenceFirstAsync(
            plan.ActivationId,
            () =>
            {
                if (!plan.AppliesTo(_authority.Current(slot.WorkflowDefinitionId, slot.SlotName), [.. _projections.Select(projection => projection.State(plan.ActivationId))]))
                    return false;
                var reservations = PrepareReservations(slot, reservationSource);
                foreach (var projection in _projections)
                    projection.Switch(plan.ActivationId, null);
                DeleteProjections(plan.ServingInItsPlace);
                ApplyReservations(slot, reservations);
                return true;
            },
            committed => committed);

        if (repaired)
            foreach (var (referenceId, retire) in plan.Retirements(_timeProvider.GetUtcNow()))
                await MoveReferenceAsync(referenceId, retire);
        return repaired;
    }

    /// <summary>Whether any store serves the activation; the caller holds the locks.</summary>
    private bool Serves(string activationId) =>
        _projections.Any(projection => projection.State(activationId) == WorkflowActivationProjectionState.Active);

    /// <summary>Deletes each named activation's projections from every store; the caller holds the locks.</summary>
    private void DeleteProjections(IEnumerable<string?> activationIds)
    {
        foreach (var projection in _projections)
        foreach (var activationId in activationIds.OfType<string>())
            projection.Delete(activationId);
    }

    /// <summary>
    /// Runs <paramref name="step"/> holding the slot authority's lock and every projection store's, in that order. A
    /// composition without the trigger serving spine has no projection store; the coordinator refuses to activate in it.
    /// </summary>
    private T Locked<T>(Func<T> step)
    {
        lock (_authority.Gate)
        {
            var held = 0;
            try
            {
                for (; held < _projections.Length; held++)
                    Monitor.Enter(_projections[held].SyncRoot);
                if (_reservationState is null) return step();
                lock (_reservationState.SyncRoot) return step();
            }
            finally
            {
                while (held > 0)
                    Monitor.Exit(_projections[--held].SyncRoot);
            }
        }
    }

    /// <summary>
    /// Makes the reference of <paramref name="activationId"/> live before the activation serves, then runs
    /// <paramref name="step"/> under the locks. When the step did not commit, the reference is put back exactly as it was,
    /// unless another call has switched the activation on or moved the reference since: a refused or failed switch changes
    /// nothing.
    /// </summary>
    private async ValueTask<T> LockedWithReferenceFirstAsync<T>(
        string? activationId,
        Func<T> step,
        Func<T, bool> committed)
    {
        if (activationId is null) return Locked(step);
        var sourceReferenceId = WorkflowActivationReferenceIdentity.Create(activationId);
        var original = await MoveReferenceAsync(sourceReferenceId, MakeLive);
        var done = false;
        try
        {
            var result = Locked(step);
            done = committed(result);
            return result;
        }
        finally
        {
            if (original is not null && !done && !Locked(() => Serves(activationId)))
                await MoveReferenceAsync(sourceReferenceId, current => current.DeletedAt is null ? original : null);
        }
    }

    /// <summary>
    /// Moves a reference as <paramref name="next"/> says, by compare-and-swap, reading it again when another writer changed
    /// it first, as the EF switch's transaction does. Nothing to move is not a failure.
    /// </summary>
    /// <returns>The reference as it was before the move, or <see langword="null"/> when nothing moved.</returns>
    private async ValueTask<WorkflowExecutableSourceReference?> MoveReferenceAsync(string sourceReferenceId, Func<WorkflowExecutableSourceReference, WorkflowExecutableSourceReference?> next)
    {
        for (var attempt = 0; attempt < MaximumAttempts; attempt++)
        {
            if (await _references.FindAsync(sourceReferenceId, CancellationToken.None) is not { } current || next(current) is not { } moved)
                return null;
            var swapped = current.DeletedAt is null
                ? await _references.TryRetireAsync(current, moved, CancellationToken.None)
                : await _references.TryRestoreAsync(current, moved, CancellationToken.None);
            if (swapped)
                return current;
        }

        throw new InvalidOperationException($"Source reference '{sourceReferenceId}' changed concurrently; retry the operation.");
    }

    private static IEnumerable<IInMemoryActivationProjection> Projection(object? store) => store switch
    {
        null => [],
        IInMemoryActivationProjection projection => [projection],
        _ => throw Unsupported(store)
    };

    private static InvalidOperationException Unsupported(object store) => new(
        $"The in-memory activation switch commits a slot and its serving projections together, and can only do so over the in-memory stores; '{store.GetType().Name}' is not one. " +
        "Compose the slot authority and the projection stores from one backend, whose persistence feature composes its own switch with them (#2230).");
}
