using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Workflows.Engine.Serving;

internal interface IEngineEventPublicationRegistration
{
    void Validate(EngineServingPlan plan, WorkflowExecutableIdentity identity, WorkflowExecutableSourceReference reference, long revision,
        IReadOnlyList<WorkflowTriggerBinding> claims);

    ValueTask<RuntimeEventPublication?> ReadAsync(string slotId, long revision, CancellationToken cancellationToken);
    ValueTask ApplyAsync(RuntimeEventPublication publication, CancellationToken cancellationToken);
}

internal static class EngineEventClaims
{
    internal static WorkflowTriggerBinding[] Create(EngineServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode mode, IReadOnlyDictionary<string, TriggerStart> starts) => plan.Served is null
        ? []
        : starts.Select(start =>
        {
            var metadata = new Dictionary<string, string> { [RuntimeEventPublication.PublishKeyMetadata] = start.Value.Key };
            if (mode == PersistenceMode.Durable) metadata.Add(RuntimeEventPublication.ModeMetadata, nameof(PersistenceMode.Durable));
            return EnginePublicationClaim.Create(identity, activationId, plan.SlotId, start.Key, RuntimeEventPublication.ReservationType,
                RuntimeEventPublication.ReservationKey(plan.SlotId, start.Key), metadata, createdAt);
        }).ToArray();
}
