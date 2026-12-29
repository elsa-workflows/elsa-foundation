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
        IReadOnlyDictionary<string, string> metadata, ValueTypeDescriptor? payloadType = null, string? providerId = null)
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
    }
    public string StimulusType { get; }
    public string StimulusHash { get; }
    public JsonElement? Input { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }
    public ValueTypeDescriptor? PayloadType { get; }
    public string? ProviderId { get; }
    [JsonIgnore] public string Fingerprint => RuntimeDeliveryFingerprint.Compute("elsa.runtime.ingress-wait-candidate.v1", this);
}
