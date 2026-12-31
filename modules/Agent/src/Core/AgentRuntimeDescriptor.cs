using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.Agent.Core;

/// <summary>Portable immutable execution material; it contains no client, credential or mutable draft reference.</summary>
public sealed record AgentRuntimeDescriptor(
    string Instructions,
    AgentModelReference Model,
    JsonElement Settings,
    JsonElement InputSchema,
    JsonElement ResultSchema,
    string CapabilitiesFingerprint,
    string SchemaProfile,
    AgentTurnLimits Limits,
    bool AllowContinuity,
    string? DefinitionId = null,
    string? DefinitionVersionId = null,
    string? Version = null,
    string? TemplateHash = null,
    string? SourceReferenceId = null)
{
    /// <summary>The profile of the invocation options a call may pass. Null means that a call takes none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InvocationControlsProfile { get; init; }
}
