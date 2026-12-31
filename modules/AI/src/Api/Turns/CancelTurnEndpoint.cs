using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Turns;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Turns;

internal sealed record AssistantTurnCancelRequest(string SessionId, string TurnId);

internal sealed record AssistantTurnCancelResponse(string TurnId, bool Cancelled);

[Post("/_elsa/assistant/sessions/{sessionId}/turns/{turnId}/cancel")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class CancelTurnEndpoint(IAssistantSessionService sessions, IAssistantTurnRegistry turns)
    : ApiEndpoint<AssistantTurnCancelRequest, AssistantApiResponse<AssistantTurnCancelResponse>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "CancelTurn";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task<AssistantApiResponse<AssistantTurnCancelResponse>> HandleAsync(AssistantTurnCancelRequest request, CancellationToken cancellationToken)
    {
        var session = await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        return AssistantApiResponse.Success(new AssistantTurnCancelResponse(request.TurnId, turns.Cancel(session.Id, request.TurnId)));
    }
}
