using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Services.Triggers;

namespace Elsa.Workflows.Runtime.Services.Executables;

internal sealed partial class PublicationActivationSwitch
{
    private readonly IReadOnlyDictionary<string, IIngressReservationPolicy> _reservationPolicies;
    private readonly InMemoryPublicationReservationState? _reservationState;
    private readonly IPersistenceAccessContextAccessor? _reservationAccess;
    private readonly InMemoryWorkflowTriggerBindingStore? _reservationBindings;

    private async ValueTask<WorkflowExecutableSourceReference?> ReadReservationSourceAsync(string activationId, CancellationToken ct) =>
        _reservationState is null ? null : await _references.FindAsync(WorkflowActivationReferenceIdentity.Create(activationId), ct)
            ?? throw new InvalidDataException("An activation reservation requires its actual source reference.");

    private IReadOnlyList<RuntimeIngressReservation> PrepareReservations(WorkflowActivationSlot slot, WorkflowExecutableSourceReference? source)
    {
        if (_reservationState is null) return [];
        var persistence = _reservationAccess?.Current.RequireScope() ?? throw new NotSupportedException("Publication reservations require a scoped physical Runtime boundary.");
        if (slot.ActiveActivationId is null) return [];
        if (source?.ActivationId != slot.ActiveActivationId || source.SlotId != slot.SlotId || _reservationBindings is null)
            throw new InvalidDataException("The publication reservation does not name the exact prepared slot source.");
        var scope = new TriggerScope(persistence, source.TenantId);
        var bindings = _reservationBindings.ListAllByActivationAsync(slot.ActiveActivationId).AsTask().GetAwaiter().GetResult();
        var descriptors = bindings.Where(binding => binding.Cardinality == TriggerCardinality.ReservationOnly)
            .GroupBy(binding => (binding.StimulusType, binding.StimulusHash)).Select(group =>
                new RuntimeIngressReservationDescriptor(group.Key.StimulusType, group.Key.StimulusHash, group.First().Metadata)).ToArray();
        var claims = RuntimeIngressReservationRules.Prepare(scope, RuntimeIngressReservation.PublicationSlotOwner, slot.SlotId, slot.Revision, slot.Revision, descriptors);
        RuntimeIngressReservationRules.CheckSemanticCandidates(claims, _reservationPolicies);
        foreach (var claim in claims)
        {
            foreach (var prior in _reservationState.Reservations.Values)
                RuntimeIngressReservationRules.CheckSemanticOwner(prior, claim, _reservationPolicies);
            if (_reservationState.Reservations.TryGetValue(claim.ReservationId, out var existing)) RuntimeIngressReservationRules.CheckOwner(existing, claim);
        }
        return claims;
    }

    private void ApplyReservations(WorkflowActivationSlot slot, IReadOnlyList<RuntimeIngressReservation> claims)
    {
        if (_reservationState is null) return;
        var persistence = _reservationAccess!.Current.RequireScope();
        var retained = claims.Select(claim => claim.ReservationId).ToHashSet(StringComparer.Ordinal);
        var removed = _reservationState.Reservations.Values.Where(claim => claim.Scope.Persistence == persistence &&
            claim.OwnerKind == RuntimeIngressReservation.PublicationSlotOwner && claim.OwnerId == slot.SlotId && !retained.Contains(claim.ReservationId)).Select(claim => claim.ReservationId).ToArray();
        foreach (var id in removed) _reservationState.Reservations.Remove(id);
        foreach (var claim in claims) _reservationState.Reservations[claim.ReservationId] = claim;
    }
}
