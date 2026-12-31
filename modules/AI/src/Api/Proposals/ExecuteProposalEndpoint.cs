using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Http;
using MinimalEndpoints;

namespace Elsa.AI.Api.Proposals;

/// <summary>Runs an approved operation. 202 when it still has to run in the user's browser.</summary>
[Post("/_elsa/assistant/proposals/{proposalId}/execute")]
[RequirePermission(AssistantPermissionKeys.Proposals)]
internal sealed class ExecuteProposalEndpoint(IAssistantProposalService proposals, IAssistantSessionService sessions)
    : ApiEndpointWithResult<AssistantProposalDecisionRequest, AssistantApiResponse<AssistantProposalExecutionResult>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ExecuteProposal";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<EndpointResult<AssistantApiResponse<AssistantProposalExecutionResult>>> HandleAsync(AssistantProposalDecisionRequest request, CancellationToken cancellationToken)
    {
        await proposals.RequireOwnedAsync(sessions, HttpContext.User, request.ProposalId, cancellationToken);
        var result = await proposals.ExecuteAsync(request.ProposalId, HttpContext.User.RequireAssistantCaller().ActorId, request.Revision, cancellationToken);
        var executed = await proposals.ValueOrOutcomeAsync(result, request.ProposalId, cancellationToken);
        return EndpointResult.Status(executed.ClientInvocation is null ? StatusCodes.Status200OK : StatusCodes.Status202Accepted, AssistantApiResponse.Success(executed));
    }
}
