using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.Serialization.Core;
using static Elsa.AI.Core.Providers.AssistantProviderPrimitives;

namespace Elsa.AI.GitHubCopilot;

/// <summary>
/// Reads the answer of a single step, in which the host drives the loop: text, or the one JSON object that
/// <see cref="GitHubCopilotPrompts.ForStep"/> asks for when the model wants a tool.
/// </summary>
internal sealed class GitHubCopilotStepResults(GitHubCopilotErrors errors)
{
    public AssistantStreamEvent Map(GitHubCopilotStreamEvent item, AssistantTurnContext context)
        => item.Kind switch
        {
            GitHubCopilotStreamEventKind.Started => new(NewId(), AssistantStreamEventKind.Started, null, null, null, DateTimeOffset.UtcNow),
            GitHubCopilotStreamEventKind.MessageDelta => TryMapStructuredResult(item.Content, context, out var result) ? result : new(NewId(), AssistantStreamEventKind.MessageDelta, item.Content, null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message),
            GitHubCopilotStreamEventKind.Completed => new(NewId(), AssistantStreamEventKind.Completed, null, null, null, DateTimeOffset.UtcNow),
            GitHubCopilotStreamEventKind.Error => errors.Reported(item.ErrorCode, "assistant.provider.github_copilot.sdk_error", item.ErrorMessage),
            _ => Error("assistant.provider.github_copilot.unknown_event", "GitHub Copilot SDK returned an unknown stream event.", 502)
        };

    private bool TryMapStructuredResult(string? content, AssistantTurnContext context, out AssistantStreamEvent result)
    {
        result = null!;
        if (string.IsNullOrWhiteSpace(content))
            return false;

        var json = ExtractJsonObject(content);
        if (json is null)
            return false;

        CopilotResult? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<CopilotResult>(json, JsonBaseline.Options);
        }
        catch (JsonException)
        {
            return false;
        }

        if (envelope is null || string.IsNullOrWhiteSpace(envelope.ResultKind))
            return false;

        result = envelope.ResultKind switch
        {
            "message" => new(NewId(), AssistantStreamEventKind.MessageDelta, envelope.Message, null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message),
            "toolCall" when envelope.ToolCall is { } toolCall && !string.IsNullOrWhiteSpace(toolCall.Name) => MapToolCall(toolCall, context),
            "error" => errors.Reported(envelope.ErrorCode, "assistant.provider.github_copilot.result_error", envelope.ErrorMessage),
            _ => Error("assistant.provider.github_copilot.unsupported_result", "GitHub Copilot returned an unsupported result protocol. Module results must come from installed tools.", 502)
        };
        return true;
    }

    // Maps a model-emitted toolCall envelope to a ToolCallRequested event. The orchestrator owns dispatch: it
    // resolves the tool from the registry and applies policy, so Risk/RequiresApproval here are advisory hints
    // derived from the advertised descriptor (mutating tools surface as requiring approval).
    private static AssistantStreamEvent MapToolCall(CopilotToolCall toolCall, AssistantTurnContext context)
    {
        var toolCallId = string.IsNullOrWhiteSpace(toolCall.Id) ? NewId() : toolCall.Id!;
        var arguments = toolCall.Arguments is { ValueKind: JsonValueKind.Object } element ? element.GetRawText() : "{}";
        var descriptor = context.AvailableTools.FirstOrDefault(x => string.Equals(x.Name, toolCall.Name, StringComparison.Ordinal));
        var risk = descriptor?.Risk ?? AssistantRisk.ReviewRequired;
        var requiresApproval = descriptor?.Mutability == AssistantToolMutability.Mutating;
        return new(NewId(), AssistantStreamEventKind.ToolCallRequested, null, toolCallId, null, DateTimeOffset.UtcNow, null,
            new AssistantToolCallRequest(toolCallId, toolCall.Name!, arguments, risk, requiresApproval));
    }

    private static string? ExtractJsonObject(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = trimmed.IndexOf('\n');
            var fenceEnd = trimmed.LastIndexOf("```", StringComparison.Ordinal);
            if (firstLineEnd >= 0 && fenceEnd > firstLineEnd)
                trimmed = trimmed[(firstLineEnd + 1)..fenceEnd].Trim();
        }

        return trimmed.StartsWith('{') && trimmed.EndsWith('}') ? trimmed : null;
    }

    private sealed record CopilotResult(
        string? ResultKind,
        string? Message,
        CopilotToolCall? ToolCall,
        string? ErrorCode,
        string? ErrorMessage);

    private sealed record CopilotToolCall(string? Id, string? Name, JsonElement? Arguments);
}
