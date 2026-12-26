using Elsa.AI.Core.Context;

namespace Elsa.AI.Core.Sessions;

public interface IAssistantSessionService
{
    Task<AssistantSession> CreateAsync(AssistantSessionCreateRequest request, CancellationToken cancellationToken = default);

    Task<AssistantSession?> FindAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<AssistantMessage> AddMessageAsync(string sessionId, AssistantMessageCreateRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<AssistantMessage>> ListMessagesAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<AssistantMessage?> FindMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default);

    Task<AssistantMessage?> FindLatestMessageAsync(string sessionId, AssistantMessageRole? role = null, CancellationToken cancellationToken = default);

    Task SetMessageStatusAsync(string sessionId, string messageId, AssistantMessageStatus status, CancellationToken cancellationToken = default);

    Task AddContextAsync(string sessionId, IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<AssistantContextAttachment>> ListContextAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Preview: the session's owner, or null when it is not found. Callers authorize on it before anything hydrates the
    /// session, takes its ownership or settles its recorded work, so a foreign caller causes none of those. The default
    /// reads <see cref="FindAsync"/>; the default session owner reads the record store's plain owner columns instead.
    /// </summary>
    async Task<AssistantSessionOwner?> FindOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
        => await FindAsync(sessionId, cancellationToken) is { } session ? new(session.ActorId, session.TenantId) : null;

    /// <summary>
    /// Preview: the sessions of the query's actor and tenant, narrowed to its workspace, newest first, at most
    /// <see cref="AssistantSessionOwnerQuery.Take"/>, older than its cursor. The owning store filters by owner before it orders
    /// and limits; there is no global read. The default refuses with <see cref="AssistantSessionQueryOutcome.Unsupported"/>,
    /// so a replacement that predates this query never falls back to scanning sessions. Implementations throw
    /// <see cref="ArgumentException"/> for a blank actor or tenant, a limit outside 1..<see cref="AssistantSessionOwnerQuery.MaxTake"/>
    /// and a cursor they did not issue.
    /// </summary>
    Task<AssistantSessionListResult> ListOwnedAsync(AssistantSessionOwnerQuery query, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantSessionListResult.Unsupported);

    /// <summary>
    /// Preview: withdraws an accepted prompt that never started: a compare-and-set from Pending to Cancelled with reason
    /// <c>withdrawn</c>, refused with <c>assistant.message.not_pending</c> when the prompt is not Pending or a turn is
    /// registered for the session, so a withdraw cannot lose to a concurrent start. A missing prompt is
    /// <c>assistant.message.not_found</c>. The default refuses with <c>assistant.message.withdraw_unsupported</c>.
    /// </summary>
    Task<AssistantResult<AssistantMessage>> WithdrawMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantMessage>.Failure("assistant.message.withdraw_unsupported",
            "The installed assistant session service cannot withdraw prompts.", 409));
}
