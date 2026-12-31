using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Prompts;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using Microsoft.AspNetCore.Routing;
using MinimalEndpoints;

namespace Elsa.AI.Api.Messages;

/// <summary>Accepts a prompt into the session. Streaming the session then runs it.</summary>
[Post("/_elsa/assistant/sessions/{sessionId}/messages")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class PostMessageEndpoint(IAssistantSessionService sessions, AssistantPromptDelivery prompts)
    : ApiEndpoint<AssistantMessageRequest, AssistantApiResponse<AssistantMessageAcceptedResponse>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "PostMessage";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<AssistantApiResponse<AssistantMessageAcceptedResponse>> HandleAsync(AssistantMessageRequest request, CancellationToken cancellationToken)
    {
        // The binder fills what the body leaves out from the query string, but URLs end up in access logs.
        if (HttpContext.Request.Query.ContainsKey(nameof(request.Content)) || HttpContext.Request.Query.ContainsKey(nameof(request.Message)))
            throw new AssistantRefusedException(new("assistant.message.in_url", "Send the prompt in the request body, never in the URL."));
        var session = await sessions.RequireOwnedAsync(HttpContext.User, (string)HttpContext.GetRouteValue("sessionId")!, cancellationToken);
        var accepted = (await prompts.DeliverAsync(session, request.ToPrompt(), cancellationToken)).ValueOrRefuse();
        return AssistantApiResponse.Success(AssistantMessageAcceptedResponse.From(accepted));
    }
}
