using System.Text.Json;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;

namespace Elsa.AI.Api;

/// <summary>The names clients see for the assistant's closed sets of values, such as <c>auto-read-only</c>.</summary>
internal static class AssistantWireNames
{
    public static string ToWireName(this Enum value) => value is AssistantContextSensitivity.Secret
        ? "secret-redacted" // A client only ever sees that a secret was there.
        : JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    /// <summary>Reads <c>manual</c>, <c>auto-read-only</c> or <c>full-auto</c>; null for anything else.</summary>
    public static AssistantAutonomyMode? ParseAutonomyMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        "manual" => AssistantAutonomyMode.Manual,
        "auto-read-only" => AssistantAutonomyMode.AutoReadOnly,
        "full-auto" => AssistantAutonomyMode.FullAuto,
        _ => null
    };

    /// <summary>Reads <c>applied</c>, <c>notApplied</c> or <c>unknown</c>; null for anything else.</summary>
    public static AssistantOwnerResolutionClaim? ParseResolutionClaim(string? claim) => claim?.Trim() switch
    {
        "applied" => AssistantOwnerResolutionClaim.Applied,
        "notApplied" => AssistantOwnerResolutionClaim.NotApplied,
        "unknown" => AssistantOwnerResolutionClaim.Unknown,
        _ => null
    };

    /// <summary>Reads how sensitive a client says an attachment is. Anything unknown counts as a secret.</summary>
    public static AssistantContextSensitivity ParseSensitivity(string? sensitivity) => sensitivity?.Trim().ToLowerInvariant() switch
    {
        "public" => AssistantContextSensitivity.Public,
        "internal" => AssistantContextSensitivity.Internal,
        "confidential" or "sensitive" => AssistantContextSensitivity.Sensitive,
        _ => AssistantContextSensitivity.Secret
    };
}
