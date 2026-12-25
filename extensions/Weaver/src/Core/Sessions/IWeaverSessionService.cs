using Elsa.Weaver.Core.Context;

namespace Elsa.Weaver.Core.Sessions;

public interface IWeaverSessionService
{
    Task<WeaverSession> CreateAsync(WeaverSessionCreateRequest request, CancellationToken cancellationToken = default);

    Task<WeaverSession?> FindAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<WeaverMessage> AddMessageAsync(string sessionId, WeaverMessageCreateRequest request, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<WeaverMessage>> ListMessagesAsync(string sessionId, CancellationToken cancellationToken = default);

    Task<WeaverMessage?> FindMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default);

    Task<WeaverMessage?> FindLatestMessageAsync(string sessionId, WeaverRole? role = null, CancellationToken cancellationToken = default);

    Task SetMessageStatusAsync(string sessionId, string messageId, WeaverMessageStatus status, CancellationToken cancellationToken = default);

    Task AddContextAsync(string sessionId, IReadOnlyCollection<WeaverContextAttachment> attachments, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<WeaverContextAttachment>> ListContextAsync(string sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Preview: the session's owner, or null when it is not found. Callers authorize on it before anything hydrates the
    /// session, takes its ownership or settles its recorded work, so a foreign caller causes none of those. The default
    /// reads <see cref="FindAsync"/>; the default session owner reads the record store's plain owner columns instead.
    /// </summary>
    async Task<WeaverSessionOwner?> FindOwnerAsync(string sessionId, CancellationToken cancellationToken = default)
        => await FindAsync(sessionId, cancellationToken) is { } session ? new(session.ActorId, session.TenantId) : null;

    /// <summary>
    /// Preview: the sessions of the query's actor and tenant, narrowed to its workspace, newest first, at most
    /// <see cref="WeaverSessionOwnerQuery.Take"/>, older than its cursor. The owning store filters by owner before it orders
    /// and limits; there is no global read. The default refuses with <see cref="WeaverSessionQueryOutcome.Unsupported"/>,
    /// so a replacement that predates this query never falls back to scanning sessions. Implementations throw
    /// <see cref="ArgumentException"/> for a blank actor or tenant, a limit outside 1..<see cref="WeaverSessionOwnerQuery.MaxTake"/>
    /// and a cursor they did not issue.
    /// </summary>
    Task<WeaverSessionListResult> ListOwnedAsync(WeaverSessionOwnerQuery query, CancellationToken cancellationToken = default)
        => Task.FromResult(WeaverSessionListResult.Unsupported);

    /// <summary>
    /// Preview: withdraws an accepted prompt that never started: a compare-and-set from Pending to Cancelled with reason
    /// <c>withdrawn</c>, refused with <c>weaver.message.not_pending</c> when the prompt is not Pending or a turn is
    /// registered for the session, so a withdraw cannot lose to a concurrent start. A missing prompt is
    /// <c>weaver.message.not_found</c>. The default refuses with <c>weaver.message.withdraw_unsupported</c>.
    /// </summary>
    Task<WeaverResult<WeaverMessage>> WithdrawMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default)
        => Task.FromResult(WeaverResult<WeaverMessage>.Failure("weaver.message.withdraw_unsupported",
            "The installed Weaver session service cannot withdraw prompts.", 409));
}
