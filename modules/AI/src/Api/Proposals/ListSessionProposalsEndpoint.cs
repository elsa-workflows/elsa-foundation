using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Proposals;

/// <summary>Preview: the session's proposals with their statuses, previews and deadlines, for the session's owner only.</summary>
[Get("/_elsa/assistant/sessions/{sessionId}/proposals")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class ListSessionProposalsEndpoint(IAssistantSessionService sessions, IAssistantProposalService proposals)
    : ApiEndpoint<AssistantSessionRouteRequest, AssistantApiResponse<IReadOnlyCollection<AssistantActionProposal>>>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "ListSessionProposals";

    public override async Task<AssistantApiResponse<IReadOnlyCollection<AssistantActionProposal>>> HandleAsync(AssistantSessionRouteRequest request, CancellationToken cancellationToken)
    {
        var session = await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        return AssistantApiResponse.Success<IReadOnlyCollection<AssistantActionProposal>>((await proposals.ListAsync(session.Id, cancellationToken)).ValueOrRefuse());
    }
}
