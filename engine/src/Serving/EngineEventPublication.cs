using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Workflows.Engine.Serving;

internal interface IEngineEventPublicationRegistration
{
    bool SupportsDurableMode { get; }
    void Validate(EngineServingPlan plan, WorkflowExecutableIdentity identity, WorkflowExecutableSourceReference reference, long revision,
        IReadOnlyList<WorkflowTriggerBinding> claims);

    ValueTask<RuntimeEventPublication?> ReadAsync(string slotId, long revision, CancellationToken cancellationToken);
    ValueTask ApplyAsync(RuntimeEventPublication publication, CancellationToken cancellationToken);
}

internal static class EngineEventClaims
{
    internal static WorkflowTriggerBinding[] Create(EngineServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode, IReadOnlyDictionary<string, TriggerStart> starts) => plan.Served is null
        ? []
        : starts.Select(start =>
        {
            var key = RuntimeEventPublication.ReservationKey(plan.SlotId, start.Key);
            var metadata = new Dictionary<string, string> { [RuntimeEventPublication.PublishKeyMetadata] = start.Value.Key };
            if (mode == PersistenceMode.Durable) metadata.Add(RuntimeEventPublication.ModeMetadata, nameof(PersistenceMode.Durable));
            return new WorkflowTriggerBinding(WorkflowTriggerBinding.BuildId(activationId, identity.ArtifactId, start.Key, key),
                identity.ArtifactId, identity.DefinitionId, identity.ArtifactVersion, identity.ArtifactHash,
                start.Key, RuntimeEventPublication.ReservationType, key, null,
                metadata,
                createdAt, activationId, plan.SlotId, TriggerCardinality.ReservationOnly, IsActive: false);
        }).ToArray();
}
