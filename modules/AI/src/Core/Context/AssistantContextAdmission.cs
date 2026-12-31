using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Core.Context;

/// <summary>Rules every <see cref="IAssistantContextProvider"/> applies before it tells the model something.</summary>
public static class AssistantContextAdmission
{
    /// <summary>How sensitive data is that a caller classified: the caller can restrict it, but can't certify that it was redacted.</summary>
    public static AssistantContextSensitivity AsAdmitted(this AssistantContextSensitivity caller) =>
        caller == AssistantContextSensitivity.SecretRedacted ? AssistantContextSensitivity.Secret :
        caller < AssistantContextSensitivity.Internal ? AssistantContextSensitivity.Internal : caller;

    /// <summary>The session, when it is active, not expired and has an actor and a tenant to decide access for. Null otherwise.</summary>
    public static async Task<AssistantSession?> FindActiveAsync(this IAssistantSessionService sessions, string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var session = await sessions.FindAsync(sessionId, cancellationToken);
        return session is { Status: AssistantSessionStatus.Active } && !string.IsNullOrWhiteSpace(session.ActorId)
            && !string.IsNullOrWhiteSpace(session.TenantId) && (session.ExpiresAt is null || session.ExpiresAt > DateTimeOffset.UtcNow) ? session : null;
    }
}
