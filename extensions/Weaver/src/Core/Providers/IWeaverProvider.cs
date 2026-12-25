using Elsa.Weaver.Core.Context;
using Elsa.Weaver.Core.Sessions;
using Elsa.Weaver.Core.Tools;
using Elsa.Weaver.Core.Turns;

namespace Elsa.Weaver.Core.Providers;

public interface IWeaverProvider
{
    string ProviderId { get; }

    Task<WeaverProviderSession> CreateSessionAsync(WeaverSession session, CancellationToken cancellationToken = default);

    /// <summary>
    /// Produces the next step of a turn. Yields <see cref="WeaverStreamEventKind.MessageDelta"/> events for
    /// assistant text and <see cref="WeaverStreamEventKind.ToolCallRequested"/> events for tools the provider
    /// wants run. The orchestrator executes any requested tools and calls this again with their results.
    /// </summary>
    IAsyncEnumerable<WeaverStreamEvent> ContinueTurnAsync(WeaverTurnContext context, CancellationToken cancellationToken = default);

    Task<WeaverToolApprovalResult> ApproveToolAsync(WeaverProviderToolApprovalRequest request, CancellationToken cancellationToken = default);

    Task<WeaverProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default);
}

public sealed record WeaverProviderSession(
    string Id,
    string ProviderId,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record WeaverProviderMessage(
    string SessionId,
    string Content,
    IReadOnlyCollection<WeaverContextAttachment> Context);

public sealed record WeaverProviderToolApprovalRequest(
    string ProviderSessionId,
    string ToolCallId,
    bool Approved,
    string? Reason);

/// <summary>
/// Preview: an explicit provider outcome shown to the user as a <see cref="WeaverStreamEventKind.Progress"/> event, such
/// as a provider conversation that could not be resumed and was replaced by a new one. The orchestrator records it on
/// the turn's audit trail. It never counts as an accepted outcome.
/// </summary>
public sealed record WeaverProviderNotice(string Code, string Label);
