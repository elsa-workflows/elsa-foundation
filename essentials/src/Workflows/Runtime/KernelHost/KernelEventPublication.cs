using Elsa.Activities;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;

namespace Elsa.Workflows.Runtime.KernelHost;

internal interface IKernelEventPublicationRegistration
{
    bool SupportsDurableMode { get; }
    void Validate(KernelServingPlan plan, WorkflowExecutableIdentity identity, WorkflowExecutableSourceReference reference, long revision,
        IReadOnlyList<WorkflowTriggerBinding> claims);

    ValueTask<RuntimeKernelEventPublication?> ReadAsync(string slotId, long revision, CancellationToken cancellationToken);
    ValueTask ApplyAsync(RuntimeKernelEventPublication publication, CancellationToken cancellationToken);
}

internal static class KernelEventClaims
{
    internal static WorkflowTriggerBinding[] Create(KernelServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode, IReadOnlyDictionary<string, TriggerStart> starts) => plan.Served is null
        ? []
        : starts.Select(start =>
        {
            var key = RuntimeKernelEventPublication.ReservationKey(plan.SlotId, start.Key);
            var metadata = new Dictionary<string, string> { [RuntimeKernelEventPublication.PublishKeyMetadata] = start.Value.Key };
            if (mode == PersistenceMode.Durable) metadata.Add(RuntimeKernelEventPublication.ModeMetadata, nameof(PersistenceMode.Durable));
            return new WorkflowTriggerBinding(WorkflowTriggerBinding.BuildId(activationId, identity.ArtifactId, start.Key, key),
                identity.ArtifactId, identity.DefinitionId, identity.ArtifactVersion, identity.ArtifactHash,
                start.Key, RuntimeKernelEventPublication.ReservationType, key, null,
                metadata,
                createdAt, activationId, plan.SlotId, TriggerCardinality.ReservationOnly, IsActive: false);
        }).ToArray();
}
