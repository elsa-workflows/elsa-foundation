using Elsa.AI.Core.Context;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Core.Turns;

/// <summary>
/// The accumulated state handed to a provider for one step of a turn. The orchestrator owns the loop,
/// history, and tool execution; the provider maps this context to its SDK and yields the next step's
/// message deltas and tool-call requests.
/// </summary>
public sealed record AssistantTurnContext(
    string SessionId,
    string ProviderSessionId,
    IReadOnlyList<AssistantTurnMessage> History,
    IReadOnlyList<AssistantToolResult> PendingToolResults,
    IReadOnlyCollection<AssistantToolDescriptor> AvailableTools,
    IReadOnlyCollection<AssistantContextAttachment> Context,
    int StepIndex,
    int MaxSteps)
{
    /// <summary>The most recent user message in the turn history, if any.</summary>
    public AssistantTurnMessage? LatestUserMessage => History.LastOrDefault(x => x.Role == AssistantMessageRole.User);

    /// <summary>Convenience factory for a single-step, single-user-message turn (tests and simple callers).</summary>
    public static AssistantTurnContext ForMessage(string sessionId, string content, IReadOnlyCollection<AssistantContextAttachment> context)
        => new(sessionId, sessionId, [new AssistantTurnMessage(AssistantMessageRole.User, content)], [], [], context, 0, 1);
}

/// <summary>A single message in the running turn's history fed to the provider on each step.</summary>
public sealed record AssistantTurnMessage(AssistantMessageRole Role, string Content, string? ToolCallId = null, string? ToolName = null);
