using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Api.Contracts;

/// <summary>Raw value evidence released by the separately-authorized and audited resolution boundary.</summary>
public sealed record ActivityExecutionValuePayloadView(
    string EvidenceId,
    string CaptureMode,
    JsonElement Payload)
{
    /// <summary>Spec 1249 (provisional): <c>plain</c> when <see cref="Payload"/> is the plain value of a complete snapshot; absent otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Format { get; init; }
}
