using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.AI.Api.ClientInvocations;

/// <summary>Records what the user's browser reports about an operation it ran.</summary>
[Post("/_elsa/assistant/sessions/{sessionId}/client-invocations/{invocationId}/acknowledgements")]
[RequirePermission(AssistantPermissionKeys.Proposals)]
internal sealed class AcknowledgeClientInvocationEndpoint(IAssistantSessionService sessions, IAssistantProposalService proposals)
    : ApiEndpoint<AssistantClientAcknowledgement, AssistantApiResponse<AssistantProposalExecutionResult>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "AcknowledgeClientInvocation";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<AssistantApiResponse<AssistantProposalExecutionResult>> HandleAsync(AssistantClientAcknowledgement request, CancellationToken cancellationToken)
    {
        var session = await sessions.RequireOwnedAsync(HttpContext.User, (string)HttpContext.GetRouteValue("sessionId")!, cancellationToken);
        var result = await proposals.AcknowledgeAsync(session.Id, (string)HttpContext.GetRouteValue("invocationId")!, session.ActorId, request, cancellationToken);
        return AssistantApiResponse.Success(result.ValueOrRefuse());
    }
}
