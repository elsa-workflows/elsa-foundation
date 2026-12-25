using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Sessions;
using Elsa.Weaver.Core.Tools;

namespace Elsa.Weaver.Core.Turns;

/// <summary>
/// The accumulated state handed to a provider for one step of a turn. The orchestrator owns the loop,
/// history, and tool execution; the provider maps this context to its SDK and yields the next step's
/// message deltas and tool-call requests.
/// </summary>
public sealed record WeaverTurnContext(
    string SessionId,
    string ProviderSessionId,
    IReadOnlyList<WeaverTurnMessage> History,
    IReadOnlyList<WeaverToolResult> PendingToolResults,
    IReadOnlyCollection<WeaverToolDescriptor> AvailableTools,
    IReadOnlyCollection<WeaverContextAttachment> Context,
    int StepIndex,
    int MaxSteps)
{
    /// <summary>The most recent user message in the turn history, if any.</summary>
    public WeaverTurnMessage? LatestUserMessage => History.LastOrDefault(x => x.Role == WeaverRole.User);

    /// <summary>Convenience factory for a single-step, single-user-message turn (tests and simple callers).</summary>
    public static WeaverTurnContext ForMessage(string sessionId, string content, IReadOnlyCollection<WeaverContextAttachment> context)
        => new(sessionId, sessionId, [new WeaverTurnMessage(WeaverRole.User, content)], [], [], context, 0, 1);
}

/// <summary>A single message in the running turn's history fed to the provider on each step.</summary>
public sealed record WeaverTurnMessage(WeaverRole Role, string Content, string? ToolCallId = null, string? ToolName = null);
