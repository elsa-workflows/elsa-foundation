using Elsa.AI.Core.Context;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;

namespace Elsa.AI.Core.Providers;

public interface IAssistantProvider
{
    string ProviderId { get; }

    Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default);

    /// <summary>
    /// Produces the next step of a turn. Yields <see cref="AssistantStreamEventKind.MessageDelta"/> events for
    /// assistant text and <see cref="AssistantStreamEventKind.ToolCallRequested"/> events for tools the provider
    /// wants run. The orchestrator executes any requested tools and calls this again with their results.
    /// </summary>
    IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, CancellationToken cancellationToken = default);

    Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default);

    Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default);
}

public sealed record AssistantProviderSession(
    string Id,
    string ProviderId,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record AssistantProviderMessage(
    string SessionId,
    string Content,
    IReadOnlyCollection<AssistantContextAttachment> Context);

public sealed record AssistantProviderToolApprovalRequest(
    string ProviderSessionId,
    string ToolCallId,
    bool Approved,
    string? Reason);

/// <summary>
/// Preview: an explicit provider outcome shown to the user as a <see cref="AssistantStreamEventKind.Progress"/> event, such
/// as a provider conversation that could not be resumed and was replaced by a new one. The orchestrator records it on
/// the turn's audit trail. It never counts as an accepted outcome.
/// </summary>
public sealed record AssistantProviderNotice(string Code, string Label);
