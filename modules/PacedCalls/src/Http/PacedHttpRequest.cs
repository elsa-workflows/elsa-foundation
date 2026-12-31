using System.Text.Json;
using System.Text.Json.Serialization;

namespace Elsa.PacedCalls.Http;

/// <summary>What a workflow sends to an HTTP endpoint: the shape of the activity's <c>Request</c>. Anything else in it is refused.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PacedHttpRequest
{
    public string Method { get; init; } = "POST";

    /// <summary>The path below <see cref="PacedHttpSettings.BaseAddress"/>, such as <c>orders/42?notify=true</c>.</summary>
    public required string Path { get; init; }

    /// <summary>Text is sent as it is, in UTF-8. Any other value is sent as JSON.</summary>
    public JsonElement? Body { get; init; }

    public string ContentType { get; init; } = "application/json";
}
