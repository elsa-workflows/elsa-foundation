using System.Security.Claims;
using Elsa.AI.Core;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Api.Authorization;

/// <summary>
/// Shared session-access authorization for every session-scoped endpoint (stream, post message, cancel
/// turn, get session, feedback). Resolves the session and confirms the current principal may access it,
/// returning the session together with an <see cref="AssistantError"/> to send when access is denied —
/// <c>null</c> error means authorized. Mirrors <see cref="AssistantProposalAuthorization"/> so a fix to the
/// access rule lands in exactly one place (issue #414).
/// </summary>
/// <remarks>
/// Authorization runs on the session's plain owner columns first. Only an authorized owner's request reads the session
/// itself, which can hydrate it, take its ownership and settle its recorded work; a foreign or missing caller causes
/// none of those, and never learns of an ownership or unavailable-state outcome.
/// </remarks>
internal static class AssistantSessionAuthorization
{
    public static async Task<(AssistantSession? Session, AssistantError? Error)> AuthorizeAsync(
        IAssistantSessionService sessions,
        ClaimsPrincipal user,
        string sessionId,
        CancellationToken ct)
    {
        var owner = await sessions.FindOwnerAsync(sessionId, ct);
        if (owner is null)
            return (null, NotFound(sessionId));
        if (!AssistantEndpointActor.CanAccess(owner.ActorId, owner.TenantId, user))
            return (null, new("assistant.session.forbidden", "The assistant session is not available to the current principal.", 403));

        var session = await sessions.FindAsync(sessionId, ct);
        return session is null ? (null, NotFound(sessionId)) : (session, null);
    }

    private static AssistantError NotFound(string sessionId) => new("assistant.session.not_found", $"Assistant session '{sessionId}' was not found.", 404);
}
