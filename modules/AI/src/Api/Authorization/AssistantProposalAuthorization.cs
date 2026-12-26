using System.Security.Claims;
using Elsa.AI.Core;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Api.Authorization;

/// <summary>
/// Shared proposal-access authorization for the proposal decision endpoints (approve, deny, execute).
/// Resolves the proposal and its owning session and confirms the current principal may act on it,
/// returning an <see cref="AssistantError"/> to send when access is denied or <c>null</c> when authorized.
/// </summary>
/// <remarks>
/// The proposal resolves to its session, and the caller is authorized on that session's plain owner columns, before
/// the proposal itself is read; reading it can hydrate the session. A foreign caller causes no hydration, takeover or
/// settlement.
/// </remarks>
internal static class AssistantProposalAuthorization
{
    public static async Task<AssistantError?> AuthorizeAsync(
        IAssistantProposalService proposals,
        IAssistantSessionService sessions,
        ClaimsPrincipal user,
        string proposalId,
        CancellationToken ct)
    {
        var sessionId = await proposals.FindSessionIdAsync(proposalId, ct);
        if (sessionId is null)
            return NotFound(proposalId);

        var owner = await sessions.FindOwnerAsync(sessionId, ct);
        if (owner is null)
            return new("assistant.session.not_found", $"Assistant session '{sessionId}' was not found.", 404);
        if (!AssistantEndpointActor.CanAccess(owner.ActorId, owner.TenantId, user))
            return new("assistant.proposal.forbidden", "The assistant proposal is not available to the current principal.", 403);

        return await proposals.FindAsync(proposalId, ct) is null ? NotFound(proposalId) : null;
    }

    private static AssistantError NotFound(string proposalId) => new("assistant.proposal.not_found", $"Proposal '{proposalId}' was not found.", 404);
}
