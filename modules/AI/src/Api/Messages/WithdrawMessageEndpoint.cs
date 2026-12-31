using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Messages;

internal sealed record WithdrawMessageRequest(string SessionId, string MessageId);

/// <summary>
/// Preview: withdraws the owner's prompt that never started (Pending to Cancelled, reason <c>withdrawn</c>); refused with 409
/// <c>assistant.message.not_pending</c> once it started, or while a turn is registered for the session.
/// </summary>
[Post("/_elsa/assistant/sessions/{sessionId}/messages/{messageId}/withdraw")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class WithdrawMessageEndpoint(IAssistantSessionService sessions) : ApiEndpoint<WithdrawMessageRequest, AssistantApiResponse<AssistantMessageViewModelResponse>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "WithdrawMessage";
        options.BodyMode = EndpointBodyMode.None;
    }

    public override async Task<AssistantApiResponse<AssistantMessageViewModelResponse>> HandleAsync(WithdrawMessageRequest request, CancellationToken cancellationToken)
    {
        var session = await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        var withdrawn = (await sessions.WithdrawMessageAsync(session.Id, request.MessageId, cancellationToken)).ValueOrRefuse();
        return AssistantApiResponse.Success(AssistantMessageViewModelResponse.From(withdrawn));
    }
}
