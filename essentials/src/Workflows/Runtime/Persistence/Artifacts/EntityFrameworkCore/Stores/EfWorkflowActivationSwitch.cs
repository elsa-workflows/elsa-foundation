using Microsoft.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Services.Triggers;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using static Elsa.Workflows.Runtime.Services.Executables.WorkflowActivationSwitchRules;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>
/// The EF Core <see cref="IWorkflowActivationSwitch"/> (#2230): each operation is one transaction of the shared
/// <see cref="RuntimeDbContext"/> over the slot row, both projection stores' states and rows, and the source references it
/// moves, staged through those stores' own rules.
/// </summary>
/// <remarks>
/// <para>
/// Every row it writes carries its revision as a concurrency token. So two operations that write one slot, or one
/// activation's projection, serialize: whichever commits second loses its write, rolls back, and reads everything again,
/// and decides again on what it reads. A discard that read an activation as prepared therefore cannot delete it once a
/// switch has made it serve, and a switch cannot switch on a projection a discard has deleted. A projection state that
/// moved while it was read is read again too (<see cref="ProjectionStaging.Moved"/>). Lost writes, unique-key races and
/// deadlocks are retried within <see cref="WorkflowActivationSwitchRules.MaximumAttempts"/> attempts; then the operation
/// fails with "changed concurrently", having committed nothing.
/// </para>
/// <para>
/// It is composed only over the EF slot authority and EF projection and reference stores that share its context, which
/// <c>AddRuntimeEntityFrameworkCore</c> registers together, and refuses any other: nothing else could commit with them.
/// </para>
/// </remarks>
public sealed partial class EfWorkflowActivationSwitch : IWorkflowActivationSwitch, IWorkflowScheduleAdoption
{
    private static readonly EfWriteRetry Commits = new(
        MaximumAttempts,
        exception => EfRelationalExceptionClassifier.IsSaveConflict(exception, EfWriteConflict.Concurrency | EfWriteConflict.UniqueKey | EfWriteConflict.Transient));

    private readonly RuntimeDbContext _context;
    private readonly IPersistenceAccessContextAccessor _accessContextAccessor;
    private readonly TimeProvider _timeProvider;
    private readonly EfWorkflowExecutableStore _executables;
    private readonly EfWorkflowActivationAuthority _authority;
    private readonly EfWorkflowTriggerBindingStore _bindings;
    private readonly EfRecurringTriggerScheduleStore? _schedules;
    private readonly EfWorkflowExecutableSourceReferenceStore _references;
    private readonly WorkflowScheduleCutoverClock? _scheduleCutoverClock;

    public EfWorkflowActivationSwitch(
        IWorkflowActivationAuthority authority,
        IWorkflowTriggerBindingStore triggerBindingStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
        IPersistenceAccessContextAccessor accessContextAccessor,
        TimeProvider timeProvider,
        IRecurringTriggerScheduleStore? recurringScheduleStore = null)
        : this(authority, triggerBindingStore, sourceReferenceStore, accessContextAccessor, timeProvider, [], recurringScheduleStore) { }

    public EfWorkflowActivationSwitch(IWorkflowActivationAuthority authority, IWorkflowTriggerBindingStore triggerBindingStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore, IPersistenceAccessContextAccessor accessContextAccessor,
        TimeProvider timeProvider, IEnumerable<IIngressReservationPolicy> reservationPolicies, IRecurringTriggerScheduleStore? recurringScheduleStore = null)
        : this(authority, triggerBindingStore, sourceReferenceStore, accessContextAccessor, timeProvider, reservationPolicies,
            recurringScheduleStore, scheduleCutoverClock: null) { }

    public EfWorkflowActivationSwitch(IWorkflowActivationAuthority authority, IWorkflowTriggerBindingStore triggerBindingStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore, IPersistenceAccessContextAccessor accessContextAccessor,
        TimeProvider timeProvider, IEnumerable<IIngressReservationPolicy> reservationPolicies, IRecurringTriggerScheduleStore? recurringScheduleStore,
        WorkflowScheduleCutoverClock? scheduleCutoverClock) : this(authority, triggerBindingStore, sourceReferenceStore, accessContextAccessor,
            timeProvider, reservationPolicies, recurringScheduleStore, scheduleCutoverClock, null) { }

    public EfWorkflowActivationSwitch(IWorkflowActivationAuthority authority, IWorkflowTriggerBindingStore triggerBindingStore,
        IWorkflowExecutableSourceReferenceStore sourceReferenceStore, IPersistenceAccessContextAccessor accessContextAccessor,
        TimeProvider timeProvider, IEnumerable<IIngressReservationPolicy> reservationPolicies, IRecurringTriggerScheduleStore? recurringScheduleStore,
        WorkflowScheduleCutoverClock? scheduleCutoverClock, IWorkflowActivationRouteGuard? routeGuard)
    {
        _scheduleCutoverClock = scheduleCutoverClock;
        _routeGuard = routeGuard;
        _reservationPolicies = RuntimeIngressReservationRules.Policies(reservationPolicies);
        _authority = authority as EfWorkflowActivationAuthority ?? throw Unsupported(authority);
        _context = _authority.Context;
        _bindings = Shared(triggerBindingStore as EfWorkflowTriggerBindingStore, triggerBindingStore, store => store.Context);
        _references = Shared(sourceReferenceStore as EfWorkflowExecutableSourceReferenceStore, sourceReferenceStore, store => store.Context);
        _schedules = recurringScheduleStore is null ? null : Shared(recurringScheduleStore as EfRecurringTriggerScheduleStore, recurringScheduleStore, store => store.Context);
        _accessContextAccessor = accessContextAccessor ?? throw new ArgumentNullException(nameof(accessContextAccessor));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _executables = new(_context, _accessContextAccessor, _timeProvider);
    }

    private readonly IWorkflowActivationRouteGuard? _routeGuard;
    private bool GuardsPeerRoutes => _routeGuard is not null && ((IWorkflowActivationSnapshot)_authority).SupportsPeerRefresh;

    public ValueTask<WorkflowActivationTransition> TryActivateAsync(WorkflowActivationSlotRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync(
            $"Activation '{request.ActivationId}' of definition '{request.WorkflowDefinitionId}' slot '{request.SlotName}'",
            async scope =>
            {
                var transition = await _authority.StageActivationAsync(request, cancellationToken);
                if (!transition.Succeeded)
                    return Step.Discard(transition);
                await ValidateRoutesAsync(transition.Slot, cancellationToken);
                var replaced = ReplacedActivation(transition);
                if (await StageSwitchAsync(scope, request.ActivationId, replaced, deleteReplaced: false, cancellationToken))
                    return Step.Moved<WorkflowActivationTransition>();
                await _references.StageMoveAsync(WorkflowActivationReferenceIdentity.Create(request.ActivationId), current => ResumeFailed(current, request.ActivationId), cancellationToken);
                if (replaced is not null)
                    await _references.StageMoveAsync(WorkflowActivationReferenceIdentity.Create(replaced), current => RetireReplaced(current, request.UpdatedAt), cancellationToken);
                var protectedArtifact = await StageProtectAsync(scope, request.ActivationId, cancellationToken);
                // The caller's lease can have run out, and then the cleanup may have deleted the executable.
                if (protectedArtifact is not null && !await _executables.StageNeededAsync(protectedArtifact, cancellationToken))
                    throw new InvalidOperationException($"Executable '{protectedArtifact}' of activation '{request.ActivationId}' is no longer stored.");
                if (replaced is not null)
                    await StageSupersedeAsync(scope, replaced, transition.Slot.SlotId, protectedArtifact, cancellationToken);
                var afterSave = await StageReservationsAsync(transition.Slot, cancellationToken, slotFenced: true);
                return Step.Commit(transition, afterSave);
            },
            cancellationToken, retryStageConflicts: GuardsPeerRoutes);
    }

    public ValueTask<bool> TryRevertAsync(WorkflowActivationRevert revert, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(revert);
        var transition = revert.Transition;
        var slot = transition.Slot;
        var candidate = slot.ActiveActivationId ?? throw new ArgumentException("Only a transition that switched an activation on can be reverted.", nameof(revert));
        var replaced = ReplacedActivation(transition);
        return RunAsync(
            $"Revert of activation '{candidate}' of definition '{slot.WorkflowDefinitionId}' slot '{slot.SlotName}'",
            async scope =>
            {
                var reverted = replaced is null
                    ? await _authority.StageDeactivationAsync(new(slot.WorkflowDefinitionId, slot.SlotName, revert.Source, slot.Revision, revert.UpdatedAt), cancellationToken, undo: true)
                    : await _authority.StageActivationAsync(
                        new(slot.WorkflowDefinitionId, slot.SlotName, replaced, transition.ReplacedSource ?? revert.Source, slot.Revision, revert.UpdatedAt, WorkflowActivationOwnershipIntent.TakeOver),
                        cancellationToken);
                if (!reverted.Succeeded)
                    return Step.Discard(false);
                await ValidateRoutesAsync(reverted.Slot, cancellationToken);
                var moved = replaced is null
                    ? await StageDeletionAsync(scope, candidate, unlessServing: false, cancellationToken) == ProjectionStaging.Moved
                    : await StageSwitchAsync(scope, replaced, candidate, deleteReplaced: true, cancellationToken);
                if (moved)
                    return Step.Moved<bool>();
                if (replaced is not null)
                    await _references.StageMoveAsync(WorkflowActivationReferenceIdentity.Create(replaced), current => RestoreReplaced(current, replaced), cancellationToken);
                await _references.StageMoveAsync(revert.Reference.SourceReferenceId, current => RetireFailed(current, revert.Reference, _timeProvider.GetUtcNow()), cancellationToken);
                var restoredArtifact = replaced is null ? null : await StageProtectAsync(scope, replaced, cancellationToken);
                await StageSupersedeAsync(scope, candidate, reverted.Slot.SlotId, restoredArtifact, cancellationToken);
                var afterSave = await StageReservationsAsync(reverted.Slot, cancellationToken, slotFenced: true);
                return Step.Commit(true, afterSave);
            },
            cancellationToken, retryStageConflicts: GuardsPeerRoutes);
    }

    private async ValueTask ValidateRoutesAsync(WorkflowActivationSlot slot, CancellationToken cancellationToken)
    {
        IWorkflowActivationSnapshot authority = _authority;
        if (!GuardsPeerRoutes || slot.ActiveActivationId is not { } activationId) return;

        // This predicate read and the slot write share the switch's Serializable transaction. A
        // concurrent commit through a different slot forces a retry against the new route set.
        var active = await authority.ListActiveAsync(cancellationToken);
        await _routeGuard!.ValidateAsync(new(slot.SlotId, slot.WorkflowDefinitionId, slot.SlotName, activationId, slot.Revision),
            active, cancellationToken);
    }

    public ValueTask<WorkflowActivationTransition> TryDeactivateAsync(
        WorkflowDeactivationSlotRequest request,
        IReadOnlyCollection<string> alsoServing,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(alsoServing);
        return RunAsync(
            $"Deactivation of definition '{request.WorkflowDefinitionId}' slot '{request.SlotName}'",
            async scope =>
            {
                var transition = await _authority.StageDeactivationAsync(request, cancellationToken);
                if (!transition.Succeeded)
                    return Step.Discard(transition);
                string?[] serving = [transition.ReplacedActivationId, .. alsoServing];
                var switchedOff = serving.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
                foreach (var activationId in switchedOff)
                    if (await StageDeletionAsync(scope, activationId, unlessServing: false, cancellationToken) == ProjectionStaging.Moved)
                        return Step.Moved<WorkflowActivationTransition>();
                foreach (var activationId in switchedOff)
                    await StageSupersedeAsync(scope, activationId, transition.Slot.SlotId, stillServed: null, cancellationToken);
                if (transition.ReplacedActivationId is { } unpublished)
                    await StageUnpublishedAsync(scope, unpublished, transition.Slot.SlotId, cancellationToken);
                var afterSave = await StageReservationsAsync(transition.Slot, cancellationToken, slotFenced: true);
                return Step.Commit(transition, afterSave);
            },
            cancellationToken);
    }

    public ValueTask<bool> TryDiscardAsync(WorkflowExecutableSourceReference reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var activationId = reference.ActivationId ?? throw new ArgumentException("Only an activation's source reference can be discarded.", nameof(reference));
        return RunAsync(
            $"Discard of activation '{activationId}'",
            async scope =>
            {
                switch (await StageDeletionAsync(scope, activationId, unlessServing: true, cancellationToken))
                {
                    case ProjectionStaging.Moved:
                        return Step.Moved<bool>();
                    case ProjectionStaging.Serves:
                        return Step.Discard(false);
                }
                await _references.StageMoveAsync(reference.SourceReferenceId, current => RetireFailed(current, reference, _timeProvider.GetUtcNow()), cancellationToken);
                return Step.Commit(true);
            },
            cancellationToken);
    }

    public ValueTask<bool> TryRepairAsync(
        WorkflowActivationSlot slot,
        IReadOnlyCollection<string> alsoServing,
        CancellationToken cancellationToken = default)
    {
        var plan = RepairPlan(slot, alsoServing);
        return RunAsync(
            $"Repair of activation '{plan.ActivationId}' of definition '{slot.WorkflowDefinitionId}' slot '{slot.SlotName}'",
            async scope =>
            {
                // The slot row is read, not written: an operation that moves the slot off this activation writes a
                // projection state this repair writes too, so the two serialize on that state's revision.
                if (!plan.AppliesTo(
                        await _authority.StageFindAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken),
                        await StageStatesAsync(scope, plan.ActivationId, cancellationToken)))
                    return Step.Discard(false);
                if (await StageRepairAsync(scope, plan, cancellationToken)) return Step.Moved<bool>();
                var afterSave = await StageReservationsAsync(slot, cancellationToken);
                return Step.Commit(true, afterSave);
            },
            cancellationToken);
    }

    private async ValueTask<bool> StageRepairAsync(string scope, WorkflowActivationRepairPlan plan, CancellationToken token)
    {
        if (await StageSwitchAsync(scope, plan.ActivationId, null, deleteReplaced: false, token)) return true;
        foreach (var other in plan.ServingInItsPlace)
            if (await StageDeletionAsync(scope, other, unlessServing: false, token) == ProjectionStaging.Moved)
                return true;
        await _references.StageMoveAsync(plan.ReferenceId, plan.ResumeOwn, token);
        foreach (var (referenceId, retire) in plan.Retirements(_timeProvider.GetUtcNow()))
            await _references.StageMoveAsync(referenceId, retire, token);
        var protectedArtifact = await StageProtectAsync(scope, plan.ActivationId, token);
        foreach (var other in plan.ServingInItsPlace)
            await StageSupersedeAsync(scope, other, plan.Slot.SlotId, protectedArtifact, token);
        return false;
    }

    /// <summary>The activation's projection state in each store, read in the transaction.</summary>
    private async ValueTask<WorkflowActivationProjectionState[]> StageStatesAsync(string scope, string activationId, CancellationToken cancellationToken) =>
        _schedules is null
            ? [await _bindings.StageStateAsync(scope, activationId, cancellationToken)]
            : [await _bindings.StageStateAsync(scope, activationId, cancellationToken), await _schedules.StageStateAsync(scope, activationId, cancellationToken)];

    /// <summary>Stages a projection switch in both stores; whether a state moved while it was read.</summary>
    private async ValueTask<bool> StageSwitchAsync(string scope, string activationId, string? replacedActivationId, bool deleteReplaced, CancellationToken cancellationToken) =>
        await _bindings.StageSwitchAsync(scope, activationId, replacedActivationId, deleteReplaced, cancellationToken) == ProjectionStaging.Moved ||
        _schedules is not null && await _schedules.StageSwitchAsync(scope, activationId, replacedActivationId, deleteReplaced, cancellationToken) == ProjectionStaging.Moved;

    /// <summary>
    /// Stages the deletion of an activation's projections in both stores: <see cref="ProjectionStaging.Moved"/> when a state
    /// moved while it was read, and with <paramref name="unlessServing"/> <see cref="ProjectionStaging.Serves"/> when either
    /// serves, which leaves both for the caller to roll back.
    /// </summary>
    private async ValueTask<ProjectionStaging> StageDeletionAsync(string scope, string activationId, bool unlessServing, CancellationToken cancellationToken)
    {
        var triggers = await _bindings.StageDeletionAsync(scope, activationId, unlessServing, cancellationToken);
        if (triggers is ProjectionStaging.Moved or ProjectionStaging.Serves || _schedules is null)
            return triggers;
        return await _schedules.StageDeletionAsync(scope, activationId, unlessServing, cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="stage"/> in one transaction until it settles: a step that commits is saved and committed, one
    /// that discards is rolled back with its value, and one whose state moved, or whose commit lost a race, runs again.
    /// </summary>
    private ValueTask<T> RunAsync<T>(string operation, Func<string, ValueTask<Step<T>>> stage, CancellationToken cancellationToken,
        bool retryStageConflicts = false) =>
        Commits.RunUntilSettledAsync<T>(
            _context,
            async () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var scope = EfRuntimeOperationalStoreSupport.RequireScope(_accessContextAccessor);
                _context.ChangeTracker.Clear();
                await using var transaction = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);
                Step<T> step;
                try
                {
                    step = await stage(scope);
                }
                catch (Exception error) when (retryStageConflicts && EfRelationalExceptionClassifier.IsTransientWriteConflict(error))
                {
                    await _context.RollbackAndClearAsync(transaction);
                    return EfWriteAttempt<T>.Retry(error);
                }
                catch
                {
                    await _context.RollbackAndClearAsync(transaction);
                    throw;
                }

                if (!step.Commits)
                {
                    await _context.RollbackAndClearAsync(transaction);
                    return step.HasMoved ? EfWriteAttempt<T>.Retry() : step.Value;
                }

                try
                {
                    return await _context.TryCommitAndClearAsync(transaction, Commits, operation, cancellationToken,
                            step.AfterSave ?? EfRuntimeKernelScheduleControlStore.AssignOrdinalsAfterSave(_context, scope)) is { } conflict
                        ? EfWriteAttempt<T>.Retry(conflict)
                        : step.Value;
                }
                catch
                {
                    _context.ChangeTracker.Clear();
                    throw;
                }
            },
            conflict => throw EfRuntimeOperationalStoreSupport.CommitFailure(operation, conflict),
            cancellationToken);

    private TStore Shared<TStore>(TStore? store, object contract, Func<TStore, RuntimeDbContext> context) where TStore : class =>
        store is not null && ReferenceEquals(context(store), _context)
            ? store
            : throw Unsupported(contract);

    private static InvalidOperationException Unsupported(object store) => new(
        $"The EF activation switch commits a slot and its serving projections in one transaction of one RuntimeDbContext, and '{store.GetType().Name}' is not an EF Runtime store over that context. " +
        "Compose the slot authority, the projection stores and the source-reference store through AddRuntimeEntityFrameworkCore (#2230).");

    /// <summary>What one attempt staged: a value to commit, a value to roll back, or a state that moved.</summary>
    private readonly record struct Step<T>(T Value, bool Commits, bool HasMoved, Func<CancellationToken, Task>? AfterSave = null);

    private static class Step
    {
        public static Step<T> Commit<T>(T value, Func<CancellationToken, Task>? afterSave = null) => new(value, true, false, afterSave);

        public static Step<T> Discard<T>(T value) => new(value, false, false);

        public static Step<T> Moved<T>() => new(default!, false, true);
    }
}
