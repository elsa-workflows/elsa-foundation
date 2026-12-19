using System.Text;
using System.Text.Json.Nodes;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Kernel.Native;

namespace Elsa.Workflows.Runtime.KernelHost;

internal interface IKernelEventPublicationRegistration
{
    bool SupportsDurableMode { get; }
    bool AdoptsExistingPublications { get; }
    void Validate(KernelServingPlan plan, WorkflowExecutableIdentity identity, WorkflowExecutableSourceReference reference, long revision,
        IReadOnlyList<WorkflowTriggerBinding> claims);

    ValueTask<RuntimeKernelEventPublication?> ReadAsync(string slotId, long revision, CancellationToken cancellationToken);
    ValueTask ApplyAsync(RuntimeKernelEventPublication publication, CancellationToken cancellationToken);
}

internal static class KernelEventClaims
{
    internal static string PublishedKey(RuntimeKernelEventEntry entry) => entry.Key ?? "event:" + entry.Name;

    internal static WorkflowTriggerBinding[] Create(KernelServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode, IReadOnlyDictionary<string, Elsa.Activities.TriggerStart> starts) => plan.Served is not null
        ? CreateClaims(plan, identity, activationId, createdAt, mode,
            starts.Select(pair => new RuntimeKernelEventEntry(pair.Key, pair.Value.Key) { Key = pair.Value.Key }))
        : [];

    internal static WorkflowTriggerBinding[] AdoptHistorical(KernelServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode) => plan.Served is { Workflow: { } workflow }
        ? CreateClaims(plan, identity, activationId, createdAt, mode,
            NativeStartTriggers.StartEvents(workflow).Select(node => new RuntimeKernelEventEntry(node.Id, Name(node))))
        : [];

    private static WorkflowTriggerBinding[] CreateClaims(KernelServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode, IEnumerable<RuntimeKernelEventEntry> entries) => entries.Select(entry =>
        {
            var key = RuntimeKernelEventPublication.ReservationKey(plan.SlotId, entry.Node);
            var metadata = new Dictionary<string, string> { [RuntimeKernelEventPublication.EventNameMetadata] = entry.Name };
            if (entry.Key is not null) metadata.Add(RuntimeKernelEventPublication.PublishKeyMetadata, entry.Key);
            if (mode == PersistenceMode.Durable) metadata.Add(RuntimeKernelEventPublication.ModeMetadata, nameof(PersistenceMode.Durable));
            return new WorkflowTriggerBinding(WorkflowTriggerBinding.BuildId(activationId, identity.ArtifactId, entry.Node, key),
                identity.ArtifactId, identity.DefinitionId, identity.ArtifactVersion, identity.ArtifactHash,
                entry.Node, RuntimeKernelEventPublication.ReservationType, key, null,
                metadata,
                createdAt, activationId, plan.SlotId, TriggerCardinality.ReservationOnly, IsActive: false);
        }).ToArray();

    internal static string Name(Node node)
    {
        if (node.Inputs.GetValueOrDefault("EventName") is not LiteralBinding { Value: JsonValue value } ||
            !value.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name) || name.Contains('\0') ||
            Encoding.UTF8.GetByteCount(name) + "event:".Length > 1024 ||
            Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)) != name)
            throw new ArgumentException($"Event start node '{node.Id}' requires a literal Event name supported by the installed store.");
        return name;
    }
}
