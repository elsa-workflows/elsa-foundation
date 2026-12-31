using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Elsa.Agent.Anthropic;

/// <summary>Reports an answer as finished only when Anthropic really finished it.</summary>
internal sealed class AnthropicChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        // The pinned SDK maps pause_turn and unknown reasons to Stop. Preserve the incomplete
        // meaning before the runtime discards provider objects and admits a business result.
        if (response.RawRepresentation is not global::Anthropic.Models.Messages.Message raw ||
            raw.StopReason?.Raw() is not ("end_turn" or "stop_sequence" or "max_tokens" or "refusal" or "tool_use"))
            response.FinishReason = new ChatFinishReason("anthropic.incomplete");
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        string? stopReason = null;
        var stopped = false;
        long? inputTokens = null;
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).WithCancellation(cancellationToken))
        {
            if (update.RawRepresentation is global::Anthropic.Models.Messages.RawMessageStreamEvent raw)
            {
                if (raw.TryPickStart(out var start)) inputTokens = start.Message.Usage.InputTokens;
                if (raw.TryPickDelta(out var delta))
                {
                    stopReason = raw.Json.TryGetProperty("delta", out var terminalDelta) &&
                        terminalDelta.ValueKind == JsonValueKind.Object &&
                        terminalDelta.TryGetProperty("stop_reason", out var reason) &&
                        reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
                    if (delta.Usage.InputTokens is { } currentInput) inputTokens = currentInput;
                }
                if (raw.TryPickStop(out _)) stopped = true;
            }
            // This SDK replaces start usage with delta usage even when the latter omits
            // input_tokens. Retain the actually observed cumulative input count, never sum it.
            foreach (var usage in update.Contents.OfType<UsageContent>())
            {
                usage.Details.InputTokenCount ??= inputTokens;
                usage.Details.TotalTokenCount = usage.Details.InputTokenCount is { } input && usage.Details.OutputTokenCount is { } output
                    ? checked(input + output) : null;
            }
            yield return update;
        }
        // The SDK repeats a coarse Stop on message_stop/usage, including pause_turn. Require
        // the actual terminal reason and message_stop; a valid JSON prefix is insufficient.
        if (!stopped || stopReason is not ("end_turn" or "stop_sequence" or "max_tokens" or "refusal" or "tool_use"))
            yield return new ChatResponseUpdate { FinishReason = new ChatFinishReason("agent.incomplete") };
    }
}
