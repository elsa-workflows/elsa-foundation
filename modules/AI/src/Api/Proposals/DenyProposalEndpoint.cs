using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Proposals;

[Post("/_elsa/assistant/proposals/{proposalId}/deny")]
[RequirePermission(AssistantPermissionKeys.Proposals)]
internal sealed class DenyProposalEndpoint(IAssistantProposalService proposals, IAssistantSessionService sessions)
    : ApiEndpoint<AssistantProposalDecisionRequest, AssistantApiResponse<AssistantActionProposal>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "DenyProposal";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<AssistantApiResponse<AssistantActionProposal>> HandleAsync(AssistantProposalDecisionRequest request, CancellationToken cancellationToken)
    {
        await proposals.RequireOwnedAsync(sessions, HttpContext.User, request.ProposalId, cancellationToken);
        var result = await proposals.DenyAsync(request.ProposalId, HttpContext.User.RequireAssistantCaller().ActorId, request.Comment ?? request.Reason, cancellationToken);
        return AssistantApiResponse.Success(await proposals.ValueOrOutcomeAsync(result, request.ProposalId, cancellationToken));
    }
}
