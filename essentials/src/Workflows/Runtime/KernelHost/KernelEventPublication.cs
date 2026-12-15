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

    ValueTask<RuntimeKernelEventPublication?> ReadAsync(WorkflowActivationSlot slot, CancellationToken cancellationToken);
    ValueTask ApplyAsync(RuntimeKernelEventPublication publication, CancellationToken cancellationToken);
}

internal static class KernelEventClaims
{
    internal static WorkflowTriggerBinding[] Create(KernelServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode, IReadOnlyDictionary<string, Elsa.Activities.TriggerStart>? starts = null)
    {
        if (plan.Served is not { Workflow: { } workflow }) return [];
        var nativeStarts = NativeStartTriggers.StartEvents(workflow).ToDictionary(node => node.Id, StringComparer.Ordinal);
        var entries = starts is null
            ? nativeStarts.Values.Select(node => new RuntimeKernelEventEntry(node.Id, Name(node)))
            : starts.Select(pair => Entry(pair.Key, pair.Value.Key, nativeStarts));
        return entries.Select(entry =>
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
    }

    private static RuntimeKernelEventEntry Entry(string node, string key, IReadOnlyDictionary<string, Node> nativeStarts)
    {
        if (key.StartsWith("event:", StringComparison.Ordinal) && nativeStarts.TryGetValue(node, out var native) &&
            ("event:" + Name(native)) == key)
            return new(node, key["event:".Length..]);
        return new(node, key) { Key = key };
    }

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
