using Elsa.Events.Core.Contracts;

namespace Elsa.Workflows.Runtime.Core.StandaloneTriggers;

/// <summary>Detached execution-model metadata for target discovery; it does not resolve a runtime interpreter.</summary>
public sealed record TriggerTargetModelDescriptor(string ModelKey, string? ProtocolKey, int? ProtocolVersion,
    IReadOnlyList<string> Profiles, bool SupportsWorkflowOwnedHttpResponse, bool AcceptsNewStarts = true);

/// <summary>Metadata fan-in through TriggerTargetModelsDiscovering; no runtime interpreter is resolved.</summary>
public interface ITriggerTargetModelSource
{
    IEnumerable<TriggerTargetModelDescriptor> GetModels();
}

/// <summary>Sequential target metadata fan-in; one aggregator owns contribution collection.</summary>
public sealed class TriggerTargetModelsDiscovering : IEvent
{
    public ICollection<TriggerTargetModelDescriptor> Models { get; } = [];
}
