using System.Text.Json;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.Serialization.Core;

namespace Elsa.AI.Core.Turns;

/// <summary>The form in which the transcript and the provider see a tool's outcome.</summary>
internal static class ToolResultMessages
{
    private static readonly JsonSerializerOptions Options = new(JsonBaseline.Options);

    public static AssistantTurnMessage Create(AssistantToolResult result) => new(AssistantMessageRole.Tool, Serialize(result), result.ToolCallId, result.ToolName);

    public static string Serialize(AssistantToolResult result) => JsonSerializer.Serialize(result, Options);
}
