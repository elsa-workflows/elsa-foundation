using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Engine.Serving;

/// <summary>
/// Something a publication owns for as long as its slot serves it. The activation switch reserves it in the transaction that
/// moves the slot, and refuses the move when another owner has it.
/// </summary>
internal static class EnginePublicationClaim
{
    internal static WorkflowTriggerBinding Create(WorkflowExecutableIdentity identity, string activationId, string slotId, string node,
        string type, string key, IReadOnlyDictionary<string, string> metadata, DateTimeOffset createdAt) =>
        new(WorkflowTriggerBinding.BuildId(activationId, identity.ArtifactId, node, key),
            identity.ArtifactId, identity.DefinitionId, identity.ArtifactVersion, identity.ArtifactHash,
            node, type, key, null, metadata, createdAt, activationId, slotId, TriggerCardinality.ReservationOnly, IsActive: false);

    /// <summary>
    /// The addresses at which requests start the workflow. A waiting activity claims none: runs of several workflows may wait
    /// at one address, also at that of a standalone trigger.
    /// </summary>
    internal static IEnumerable<WorkflowTriggerBinding> CreateForRequests(EngineServingPlan plan, WorkflowExecutableIdentity identity,
        string activationId, DateTimeOffset createdAt) =>
        plan.State.Slots[plan.SlotId].RequestStarts!.SelectMany(start => start.Value.Addresses.Select(address =>
            Create(identity, activationId, plan.SlotId, start.Key, address.StimulusType, address.StimulusHash, address.Metadata, createdAt)));
}
