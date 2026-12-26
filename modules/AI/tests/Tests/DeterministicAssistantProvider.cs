using System.Runtime.CompilerServices;
using Elsa.AI.Core;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using static Elsa.AI.Core.Providers.AssistantProviderPrimitives;

namespace Elsa.AI.Tests;

/// <summary>
/// A provider with no external dependencies that drives a scripted multi-step turn based on prompt keywords.
/// It exists to validate the turn orchestrator end-to-end (tool calls, tool-result feedback, proposal pauses)
/// without a real model. The tools it names ("echo", "apply-change") are resolved from the registry by the
/// orchestrator, so callers register matching <see cref="IAssistantTool"/>s to exercise behavior.
/// </summary>
internal sealed class DeterministicAssistantProvider : IAssistantProvider
{
    public const string Id = "deterministic-test";

    public const string ReadOnlyToolName = "echo";
    public const string MutatingToolName = "apply-change";

    public string ProviderId => Id;

    public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantProviderSession(session.Id, ProviderId, new Dictionary<string, string>
        {
            ["adapter"] = "deterministic",
            ["status"] = "available"
        }));

    public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        var content = context.LatestUserMessage?.Content ?? string.Empty;

        // A two-tool plan exercised across multiple steps.
        if (Contains(content, "multi-step"))
        {
            if (context.StepIndex == 0)
            {
                yield return ToolCall("call-1", ReadOnlyToolName, """{"text":"first"}""", AssistantRisk.ReadOnly, false);
                yield break;
            }

            if (context.StepIndex == 1)
            {
                yield return ToolCall("call-2", ReadOnlyToolName, """{"text":"second"}""", AssistantRisk.ReadOnly, false);
                yield break;
            }

            yield return Delta($"Completed multi-step plan with {context.PendingToolResults.Count} tool result(s).");
            yield break;
        }

        // Once tool results are available, summarize them and end the turn.
        if (context.PendingToolResults.Count > 0)
        {
            var summary = string.Join("; ", context.PendingToolResults.Select(x => x.Content));
            yield return Delta($"Tool results: {summary}");
            yield break;
        }

        if (Contains(content, "use tool") || Contains(content, "read"))
        {
            yield return ToolCall("call-1", ReadOnlyToolName, """{"text":"hello"}""", AssistantRisk.ReadOnly, false);
            yield break;
        }

        if (Contains(content, "mutate") || Contains(content, "apply change"))
        {
            yield return ToolCall("call-1", MutatingToolName, """{"change":"add-activity"}""", AssistantRisk.ReviewRequired, true);
            yield break;
        }

        yield return Delta("Deterministic assistant provider response.");
    }

    public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantToolApprovalResult(request.Approved, request.Approved ? "Tool approval accepted by deterministic provider." : "Tool approval denied by deterministic provider."));

    public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantProviderDiagnostics(
            ProviderId,
            IsAvailable: true,
            Status: "Deterministic provider is available for backend contract validation.",
            AssistantProviderKind.ProviderSdkBinding,
            [AssistantProviderOperation.Chat, AssistantProviderOperation.Streaming, AssistantProviderOperation.ToolApproval],
            AssistantProviderRiskProfile.ReadOnly,
            new Dictionary<string, string> { ["adapter"] = "deterministic" }));

    private static AssistantStreamEvent Delta(string content)
        => new(NewId(), AssistantStreamEventKind.MessageDelta, content, null, null, DateTimeOffset.UtcNow, AssistantResultKind.Message);

    private static AssistantStreamEvent ToolCall(string toolCallId, string toolName, string arguments, AssistantRisk risk, bool requiresApproval)
        => new(NewId(), AssistantStreamEventKind.ToolCallRequested, null, toolCallId, null, DateTimeOffset.UtcNow, null, new AssistantToolCallRequest(toolCallId, toolName, arguments, risk, requiresApproval));

    private static bool Contains(string content, string value) => content.Contains(value, StringComparison.OrdinalIgnoreCase);

}
