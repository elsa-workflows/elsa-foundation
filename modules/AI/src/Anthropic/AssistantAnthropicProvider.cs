using System.Runtime.CompilerServices;
using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Elsa.AI.Core.Providers.AssistantProviderPrimitives;

namespace Elsa.AI.Anthropic;

/// <summary>
/// A real, model-backed assistant provider driven by the host orchestrator (NOT an <c>IAssistantHarness</c>). It maps the
/// orchestrator's accumulated <see cref="AssistantTurnContext"/> to Microsoft.Extensions.AI <see cref="ChatMessage"/>s,
/// advertises the registry tools as declaration-only functions, and streams one step: assistant text becomes
/// <see cref="AssistantStreamEventKind.MessageDelta"/> events and model tool calls become
/// <see cref="AssistantStreamEventKind.ToolCallRequested"/> events. The orchestrator owns the loop, executes the tools
/// through the policy-aware invoker (so mutations are gated by autonomy mode), and calls back with their results.
/// </summary>
internal sealed class AssistantAnthropicProvider(
    IAnthropicChatClientFactory chatClientFactory,
    IOptions<AssistantAnthropicOptions> options,
    ILogger<AssistantAnthropicProvider> logger) : IAssistantProvider
{
    public const string Id = "anthropic";

    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);

    public string ProviderId => Id;

    public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
    {
        var readiness = AnthropicReadiness.Of(options.Value);
        return Task.FromResult(new AssistantProviderSession(session.Id, ProviderId, new Dictionary<string, string>
        {
            ["adapter"] = "anthropic",
            ["model"] = options.Value.Model,
            ["status"] = readiness.Available ? "configured" : readiness.Code
        }));
    }

    public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var readiness = AnthropicReadiness.Of(options.Value);
        if (!readiness.Available)
        {
            yield return Error("assistant.provider.anthropic.unavailable", readiness.Status, 503);
            yield break;
        }

        var messages = new AnthropicTranscript(options.Value).Build(context);
        var chatOptions = BuildChatOptions(context);

        using var chatClient = chatClientFactory.Create(readiness.ApiKey!, options.Value.Model);
        await using var enumerator = chatClient.GetStreamingResponseAsync(messages, chatOptions, cancellationToken).GetAsyncEnumerator(cancellationToken);

        while (true)
        {
            ChatResponseUpdate update;
            AssistantStreamEvent? failure = null;
            try
            {
                if (!await enumerator.MoveNextAsync())
                    break;
                update = enumerator.Current;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Never hand the raw exception to the sink: its rendering (message, inner chain, stack)
                // can embed the API key. Log the redacted rendering instead (issue #414 item 7).
                logger.LogDebug("Anthropic streaming turn failed for session {SessionId}: {Error}", context.SessionId, Normalize(ex.ToString()));
                failure = Error("assistant.provider.anthropic.turn_failed", Normalize(ex), 502);
                update = null!;
            }

            if (failure is not null)
            {
                yield return failure;
                yield break;
            }

            foreach (var streamEvent in MapUpdate(update, context))
                yield return streamEvent;
        }
    }

    // Not used by this provider: tool approval is owned by the orchestrator's policy-aware invoker, not the model SDK.
    public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantToolApprovalResult(false, "The Anthropic provider does not approve tools directly; the orchestrator gates mutations by autonomy mode."));

    public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var readiness = AnthropicReadiness.Of(options.Value);
        return Task.FromResult(new AssistantProviderDiagnostics(
            ProviderId,
            readiness.Available,
            readiness.Status,
            AssistantProviderKind.ProviderSdkBinding,
            [AssistantProviderOperation.Chat, AssistantProviderOperation.Streaming],
            AssistantProviderRiskProfile.ReviewRequired,
            new Dictionary<string, string>
            {
                ["adapter"] = "anthropic",
                ["model"] = options.Value.Model,
                ["statusCode"] = readiness.Code,
                ["authMode"] = readiness.AuthMode,
                ["sdkPackage"] = "Anthropic"
            }));
    }

    private IEnumerable<AssistantStreamEvent> MapUpdate(ChatResponseUpdate update, AssistantTurnContext context)
    {
        foreach (var content in update.Contents)
        {
            switch (content)
            {
                case TextContent text when !string.IsNullOrEmpty(text.Text):
                    yield return new(NewId(), AssistantStreamEventKind.MessageDelta, text.Text, null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message);
                    break;
                case FunctionCallContent call:
                    yield return MapToolCall(call, context);
                    break;
            }
        }
    }

    // The orchestrator owns dispatch and policy: Risk/RequiresApproval are advisory hints from the advertised
    // descriptor (mutating tools surface as requiring approval), mirroring the other providers.
    private AssistantStreamEvent MapToolCall(FunctionCallContent call, AssistantTurnContext context)
    {
        var arguments = call.Arguments is { Count: > 0 } args ? JsonSerializer.Serialize(args, JsonOptions) : "{}";
        var descriptor = context.AvailableTools.FirstOrDefault(x => string.Equals(x.Name, call.Name, StringComparison.Ordinal));
        var risk = descriptor?.Risk ?? AssistantRisk.ReviewRequired;
        var requiresApproval = descriptor?.Mutability == AssistantToolMutability.Mutating;
        var callId = string.IsNullOrWhiteSpace(call.CallId) ? NewId() : call.CallId;
        return new(NewId(), AssistantStreamEventKind.ToolCallRequested, null, callId, null, DateTimeOffset.UtcNow, null,
            new AssistantToolCallRequest(callId, call.Name, arguments, risk, requiresApproval));
    }

    private ChatOptions BuildChatOptions(AssistantTurnContext context)
    {
        var chatOptions = new ChatOptions { MaxOutputTokens = options.Value.MaxOutputTokens };
        if (context.AvailableTools.Count > 0)
            chatOptions.Tools = AssistantToolAIFunctions.CreateDeclarations(context.AvailableTools).Cast<AITool>().ToList();
        return chatOptions;
    }

    private string Normalize(Exception ex)
        => Normalize(string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);

    // Redacts the one secret this provider holds — the resolved API key (configured or env-var).
    // A blank message stays blank.
    private string Normalize(string message)
        => AssistantLogRedaction.Redact(message, [AnthropicReadiness.ResolveApiKey(options.Value, out _)], message);
}
