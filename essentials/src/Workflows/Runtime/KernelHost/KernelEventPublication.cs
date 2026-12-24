using System.Text;
using System.Text.Json.Nodes;
using Elsa.Activities;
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
    private const string HistoricalNamespace = "event";
    private const string HistoricalPrefix = HistoricalNamespace + ":";

    internal static string PublishedKey(RuntimeKernelEventEntry entry) => entry.Key ?? HistoricalPrefix + entry.Name;

    // The name-only record belongs to the old Event implementation. An installed index for another
    // activity may have an EventName input, but only its full published key carries start authority.
    internal static IEnumerable<Node> HistoricalStartNodes(Workflow workflow) =>
        NativeStartTriggers.StartEvents(workflow).Where(node => node.Hosted is null or
            { KeyPrefix: HistoricalNamespace, ReadsVersionZeroWaitState: true });

    internal static IReadOnlyDictionary<string, string> HistoricalStarts(Workflow workflow, IEnumerable<ITriggerIndex> indexes)
    {
        var candidates = HistoricalStartNodes(workflow).ToDictionary(node => node.Id, StringComparer.Ordinal);
        // Prototype fixtures supply their explicit legacy shape. Installed activities must also attest the key.
        var starts = candidates.Values.Where(node => node.Hosted is null)
            .ToDictionary(node => node.Id, Name, StringComparer.Ordinal);
        foreach (var index in indexes.Where(index => index.KeyPrefix == HistoricalNamespace))
        {
            var triggers = KernelActivationCoordinator.DescribeTriggers(workflow, index.ActivityTypes)
                .Where(trigger => candidates.TryGetValue(trigger.ActivityId, out var node) && node.Hosted is not null).ToArray();
            if (triggers.Length == 0) continue;

            var selection = index.Check(triggers, []);
            if (selection.Refusals.FirstOrDefault() is { } refusal)
                throw new ArgumentException(refusal.Message);
            foreach (var trigger in triggers)
            {
                var name = Name(candidates[trigger.ActivityId]);
                if (selection.Starts.GetValueOrDefault(trigger.ActivityId) is { Reach: TriggerReach.Publish } start &&
                    start.Key == HistoricalPrefix + name && !starts.TryAdd(trigger.ActivityId, name))
                    throw new ArgumentException($"Multiple trigger indexes selected the historical start at '{trigger.ActivityId}'.");
            }
        }
        return starts;
    }

    internal static WorkflowTriggerBinding[] Create(KernelServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode, IReadOnlyDictionary<string, Elsa.Activities.TriggerStart> starts) => plan.Served is not null
        ? CreateClaims(plan, identity, activationId, createdAt, mode,
            starts.Select(pair => new RuntimeKernelEventEntry(pair.Key, pair.Value.Key) { Key = pair.Value.Key }))
        : [];

    internal static WorkflowTriggerBinding[] AdoptHistorical(KernelServingPlan plan, WorkflowExecutableIdentity identity, string activationId,
        DateTimeOffset createdAt, PersistenceMode? mode, IEnumerable<ITriggerIndex> indexes) => plan.Served is { Workflow: { } workflow }
        ? CreateClaims(plan, identity, activationId, createdAt, mode,
            HistoricalStarts(workflow, indexes).Select(start => new RuntimeKernelEventEntry(start.Key, start.Value)))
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

    private static string Name(Node node)
    {
        if (node.Inputs.GetValueOrDefault("EventName") is not LiteralBinding { Value: JsonValue value } ||
            !value.TryGetValue<string>(out var name) || string.IsNullOrWhiteSpace(name) || name.Contains('\0') ||
            Encoding.UTF8.GetByteCount(name) + HistoricalPrefix.Length > 1024 ||
            Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(name)) != name)
            throw new ArgumentException($"Event start node '{node.Id}' requires a literal Event name supported by the installed store.");
        return name;
    }
}
