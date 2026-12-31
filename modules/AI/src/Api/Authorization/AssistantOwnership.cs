using System.Security.Claims;
using Elsa.AI.Core;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Api.Authorization;

/// <summary>
/// Admits a caller to their own sessions and proposals only. The session's plain owner columns decide first: reading a session or a
/// proposal can load it, take its ownership and settle its recorded work, and someone else's request must cause none of that.
/// </summary>
internal static class AssistantOwnership
{
    public static async Task<AssistantSession> RequireOwnedAsync(this IAssistantSessionService sessions, ClaimsPrincipal user, string sessionId, CancellationToken cancellationToken)
    {
        await sessions.RequireOwnerAsync(user, sessionId, "assistant.session.forbidden", "The assistant session is not available to the current principal.", cancellationToken);
        return await sessions.FindAsync(sessionId, cancellationToken) ?? throw SessionNotFound(sessionId);
    }

    public static async Task RequireOwnedAsync(this IAssistantProposalService proposals, IAssistantSessionService sessions, ClaimsPrincipal user, string proposalId,
        CancellationToken cancellationToken)
    {
        var sessionId = await proposals.FindSessionIdAsync(proposalId, cancellationToken) ?? throw ProposalNotFound(proposalId);
        await sessions.RequireOwnerAsync(user, sessionId, "assistant.proposal.forbidden", "The assistant proposal is not available to the current principal.", cancellationToken);
        if (await proposals.FindAsync(proposalId, cancellationToken) is null)
            throw ProposalNotFound(proposalId);
    }

    private static async Task RequireOwnerAsync(this IAssistantSessionService sessions, ClaimsPrincipal user, string sessionId, string code, string message, CancellationToken cancellationToken)
    {
        var owner = await sessions.FindOwnerAsync(sessionId, cancellationToken) ?? throw SessionNotFound(sessionId);
        if (user.FindAssistantCaller() != owner)
            throw new AssistantRefusedException(new(code, message, 403));
    }

    private static AssistantRefusedException SessionNotFound(string sessionId) =>
        new(new AssistantError("assistant.session.not_found", $"Assistant session '{sessionId}' was not found.", 404));

    private static AssistantRefusedException ProposalNotFound(string proposalId) =>
        new(new AssistantError("assistant.proposal.not_found", $"Proposal '{proposalId}' was not found.", 404));
}
