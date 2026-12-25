using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elsa.Primitives.Models;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>Detached source input for selecting ordinary waits before any accepted-source effects.</summary>
/// <remarks>This contains no selected recipient, publisher identity or delivery authority.</remarks>
public sealed class RuntimeIngressWaitCandidate
{
    [JsonConstructor]
    public RuntimeIngressWaitCandidate(string stimulusType, string stimulusHash, JsonElement? input,
        IReadOnlyDictionary<string, string> metadata, ValueTypeDescriptor? payloadType = null, string? providerId = null,
        IReadOnlyList<RuntimeIngressWaitObservation>? observedWaits = null)
    {
        RuntimeDeliveryFingerprint.Text(stimulusType, nameof(stimulusType));
        RuntimeDeliveryFingerprint.Text(stimulusHash, nameof(stimulusHash));
        ArgumentNullException.ThrowIfNull(metadata);
        if (input is { ValueKind: JsonValueKind.Undefined }) throw new ArgumentException("Wait input must be defined.", nameof(input));
        if ((payloadType is null) != (providerId is null)) throw new ArgumentException("Typed wait input requires its provider identity.");
        if (providerId is not null) RuntimeDeliveryFingerprint.Text(providerId, nameof(providerId));
        StimulusType = stimulusType; StimulusHash = stimulusHash; Input = input?.Clone();
        Metadata = new ReadOnlyDictionary<string, string>(metadata.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal));
        PayloadType = payloadType; ProviderId = providerId;
        if (observedWaits is not null)
        {
            if (observedWaits.Any(item => item is null) || observedWaits.Select(item => (item.WorkflowExecutionId, item.BookmarkId)).Distinct().Count() != observedWaits.Count)
                throw new ArgumentException("A source policy observation must contain each physical wait once.", nameof(observedWaits));
            ObservedWaits = Array.AsReadOnly(observedWaits.OrderBy(item => item.WorkflowExecutionId, StringComparer.Ordinal)
                .ThenBy(item => item.BookmarkId, StringComparer.Ordinal).ToArray());
        }
    }
    public string StimulusType { get; }
    public string StimulusHash { get; }
    public JsonElement? Input { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public ValueTypeDescriptor? PayloadType { get; }
    public string? ProviderId { get; }
    /// <summary>Optional complete source-policy observation; providers must reject an added or changed wait before effects.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RuntimeIngressWaitObservation>? ObservedWaits { get; }
    /// <summary>Whether the source looked for waiting workflows and found none.</summary>
    [JsonIgnore] public bool HasNoObservedWaits => ObservedWaits is { Count: 0 };
    [JsonIgnore] public string Fingerprint => RuntimeDeliveryFingerprint.Compute("elsa.runtime.ingress-wait-candidate.v1", this);
}

/// <summary>A module's pre-effect source-policy observation. This data alone grants no resume authority.</summary>
public sealed record RuntimeIngressWaitObservation
{
    [JsonConstructor]
    public RuntimeIngressWaitObservation(string workflowExecutionId, string bookmarkId, long generation, string registrationFingerprint)
    {
        RuntimeDeliveryFingerprint.Text(workflowExecutionId, nameof(workflowExecutionId)); RuntimeDeliveryFingerprint.Text(bookmarkId, nameof(bookmarkId));
        RuntimeDeliveryFingerprint.Hash(registrationFingerprint, nameof(registrationFingerprint));
        if (generation <= 0) throw new ArgumentOutOfRangeException(nameof(generation));
        WorkflowExecutionId = workflowExecutionId; BookmarkId = bookmarkId; Generation = generation; RegistrationFingerprint = registrationFingerprint;
    }
    public string WorkflowExecutionId { get; }
    public string BookmarkId { get; }
    public long Generation { get; }
    public string RegistrationFingerprint { get; }
    public static RuntimeIngressWaitObservation From(BookmarkStateObservation observation) => new(observation.State.WorkflowExecutionId,
        observation.State.BookmarkId, observation.Generation, RuntimeDeliveryFingerprint.Compute("elsa.runtime.ingress-wait-observation.v1", observation.State));
    public bool Matches(BookmarkStateObservation observation) => this == From(observation);
}
