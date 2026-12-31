using System.Text.Json;

namespace Elsa.AI.Api;

/// <summary>The Studio screen the user is on.</summary>
internal sealed class AssistantSurfaceRequest
{
    public string Route { get; init; } = "/";
    public string? ResourceType { get; init; }
    public string? ResourceId { get; init; }
    public JsonElement? Selection { get; init; }
}
