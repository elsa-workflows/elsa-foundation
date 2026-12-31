using System.Text.Json.Serialization;
using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.ClientInvocations;

/// <summary>Preview: the owner's statement about an uncertain client operation. It is never a receipt.</summary>
internal sealed class AssistantClientInvocationResolutionRequest
{
    [JsonIgnore] // From the route.
    public string SessionId { get; set; } = string.Empty;

    [JsonIgnore] // From the route.
    public string InvocationId { get; set; } = string.Empty;

    /// <summary><c>applied</c>, <c>notApplied</c> or <c>unknown</c>.</summary>
    public string? Claim { get; set; }
}

/// <summary>
/// Preview: records the statement on the proposal and releases only that operation's claim. Repeating the same statement changes nothing.
/// </summary>
[Post("/_elsa/assistant/sessions/{sessionId}/client-invocations/{invocationId}/resolution")]
[RequirePermission(AssistantPermissionKeys.Proposals)]
internal sealed class ResolveClientInvocationEndpoint(IAssistantSessionService sessions, IAssistantProposalService proposals)
    : ApiEndpoint<AssistantClientInvocationResolutionRequest, AssistantApiResponse<AssistantActionProposal>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ResolveClientInvocation";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<AssistantApiResponse<AssistantActionProposal>> HandleAsync(AssistantClientInvocationResolutionRequest request, CancellationToken cancellationToken)
    {
        var session = await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        if (AssistantWireNames.ParseResolutionClaim(request.Claim) is not { } claim)
            throw new AssistantRefusedException(new("assistant.invocation.resolution_invalid", "Send claim applied, notApplied or unknown."));
        var result = await proposals.ResolveClientInvocationAsync(session.Id, request.InvocationId, session.ActorId, claim, cancellationToken);
        return AssistantApiResponse.Success(result.ValueOrRefuse());
    }
}
