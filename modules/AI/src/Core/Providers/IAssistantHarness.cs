using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Core.Providers;

/// <summary>
/// A provider that owns its own multi-step agent loop (e.g. the GitHub Copilot SDK harness). When a registered
/// <see cref="IAssistantProvider"/> also implements this, the orchestrator delegates the whole turn to it — running tools,
/// reasoning, and planning inside the vendor harness — rather than driving the host step loop. Providers that do not
/// implement it use the host orchestrator over <see cref="IAssistantProvider.ContinueTurnAsync"/>.
/// </summary>
public interface IAssistantHarness
{
    AssistantHarnessCapabilities Capabilities { get; }

    IAsyncEnumerable<AssistantStreamEvent> RunTurnAsync(AssistantHarnessTurnRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Features a harness/provider supports, so the host can render and degrade per capability instead of assuming a
/// uniform feature set across providers.
/// </summary>
[Flags]
public enum AssistantHarnessCapabilities
{
    None = 0,
    Tools = 1 << 0,
    Reasoning = 1 << 1,
    Usage = 1 << 2,
    Plan = 1 << 3,
    Delegation = 1 << 4,
    Mcp = 1 << 5,
    Permissions = 1 << 6
}

/// <summary>The full-turn request handed to a loop-owning harness.</summary>
public sealed record AssistantHarnessTurnRequest(
    string SessionId,
    string ActorId,
    IReadOnlyList<AssistantTurnMessage> History,
    IReadOnlyCollection<AssistantContextAttachment> Context,
    IReadOnlyCollection<IAssistantTool> Tools,
    AssistantPolicy Policy)
{
    public AssistantTurnMessage? LatestUserMessage => History.LastOrDefault(x => x.Role == AssistantMessageRole.User);
    public string TurnId { get; init; } = string.Empty;
    public string TenantId { get; init; } = string.Empty;
    public AssistantClientBinding? Client { get; init; }
    public IReadOnlyList<AssistantToolResult> PendingToolResults { get; init; } = [];
    public bool IsReceiptContinuation { get; init; }
    /// <summary>Server-owned dispatch boundary for recording and admitting results before the harness sends them to its provider.</summary>
    public IAssistantToolInvoker? ToolInvoker { get; init; }
}
