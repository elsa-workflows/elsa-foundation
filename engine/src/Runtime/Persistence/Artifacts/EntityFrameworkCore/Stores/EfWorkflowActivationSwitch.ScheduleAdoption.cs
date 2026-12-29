using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores.EfRuntimeOperationalStoreSupport;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

public sealed partial class EfWorkflowActivationSwitch
{
    async ValueTask<bool> IWorkflowScheduleAdoption.TryAdoptSchedulesAsync(WorkflowActivationSlot slot,
        WorkflowExecutableSourceReference source, IReadOnlyCollection<WorkflowTriggerBinding> claims,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(claims);
        var activationId = slot.ActiveActivationId ?? throw new ArgumentException("Only a slot that names an activation adopts schedules.", nameof(slot));
        if (claims.Count == 0 || claims.Any(binding => binding.StimulusType != RuntimeScheduleOccurrence.ReservationType))
            throw new ArgumentException("Schedule adoption requires the selected publication's exact schedule claims.", nameof(claims));
        var desired = claims.ToArray();

        return await RunAsync($"Schedule adoption for activation '{activationId}'", async scope =>
        {
            if (!await EfAdmissionTargetFence.LockSlotAsync(_context, scope, slot.WorkflowDefinitionId, slot.SlotName, slot, cancellationToken) ||
                !await EfAdmissionTargetFence.LockSourceAsync(_references, scope, source, cancellationToken))
                return Step.Discard(false);

            if (source.SourceReferenceId != WorkflowActivationReferenceIdentity.Create(activationId) || source.ActivationId != activationId ||
                source.SlotId != slot.SlotId || !source.IsLive(_timeProvider.GetUtcNow()))
                throw new InvalidDataException("Schedule adoption requires the active slot's exact live publication source.");
            if ((await StageStatesAsync(scope, activationId, cancellationToken)).Any(state => state != WorkflowActivationProjectionState.Active))
                throw new InvalidDataException("Schedule adoption requires an active publication projection.");

            var persistence = new PersistenceScope(scope);
            _accessContextAccessor.Current.EnsureTenantScope(source.TenantId);
            if (source.TenantId is null && scope != PersistenceScope.DefaultValue)
                throw new InvalidDataException("Schedule adoption requires an exact tenant on publications outside the default scope.");
            var controls = EfRuntimeScheduleControlStore.Describe(new(persistence, source.TenantId), slot, source, desired);
            var executable = await new EfWorkflowExecutableStore(_context, _accessContextAccessor).FindAsync(source.ArtifactId, cancellationToken);
            if (executable is null || controls.Any(control => control.Owner!.Executable.ArtifactId != executable.Identity.ArtifactId ||
                    control.Owner.Executable.ArtifactHash != executable.Identity.ArtifactHash || !executable.NodesById.ContainsKey(control.TriggerNode)))
                throw new InvalidDataException("The schedule claims differ from the selected immutable executable.");

            // An old workflow pump can already hold a cursor when this transaction begins. It needs an explicit
            // handoff before the Engine scheduler may replace it. A cursor of this activation counts whatever its state.
            var scopeHash = Hash(scope);
            var activeId = Encode(activationId);
            if (await _context.RecurringTriggerSchedules.AsNoTracking().AnyAsync(row => row.ScopeKeyHash == scopeHash &&
                    (row.ActivationId == activeId || (row.IsActive || row.ClaimOwnerId != null) &&
                        (row.ArtifactId != null || row.ActivationId != null)), cancellationToken))
                throw new InvalidOperationException("The Runtime store has a legacy recurring workflow cursor. Keep the legacy scheduler for this store or use a fresh Runtime database before enabling Engine Timer and Cron.");

            await _bindings.StageBindingAdoptionAsync(scope, activationId, RuntimeScheduleOccurrence.ReservationType,
                desired, cancellationToken);
            var afterSave = await StageReservationsAsync(slot, cancellationToken, desired);
            if (!source.IsLive(_timeProvider.GetUtcNow())) return Step.Discard(false);
            return Step.Commit(true, afterSave);
        }, cancellationToken);
    }
}
