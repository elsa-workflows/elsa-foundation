using System.Text.Json.Serialization;
using Elsa.AI.Api.Authorization;
using Elsa.AI.Core;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Sessions;

/// <summary>Preview: changes nothing but the autonomy. The mode and the revision are both required.</summary>
internal sealed class AssistantSessionAutonomyRequest
{
    [JsonIgnore] // From the route.
    public string SessionId { get; set; } = string.Empty;

    /// <summary><c>manual</c>, <c>auto-read-only</c> or <c>full-auto</c>; lowered to the session's current ceiling.</summary>
    public string? AutonomyMode { get; set; }

    /// <summary>The policy revision the caller last acknowledged.</summary>
    public long? ExpectedRevision { get; set; }
}

/// <summary>Preview: changes the session's autonomy, on the condition that its policy is still the one the caller saw.</summary>
[Put("/_elsa/assistant/sessions/{sessionId}/autonomy")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class ChangeAutonomyEndpoint(IAssistantSessionService sessions, IAssistantSessionPolicyService policies)
    : ApiEndpoint<AssistantSessionAutonomyRequest, AssistantApiResponse<AssistantSessionPolicyResponse>>
{
    private const string InvalidCode = "assistant.session.autonomy_invalid";

    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ChangeAutonomy";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<AssistantApiResponse<AssistantSessionPolicyResponse>> HandleAsync(AssistantSessionAutonomyRequest request, CancellationToken cancellationToken)
    {
        if (request.ExpectedRevision is not { } expectedRevision || AssistantWireNames.ParseAutonomyMode(request.AutonomyMode) is not { } mode)
            throw new AssistantRefusedException(new(InvalidCode, "Send a defined autonomy mode (manual, auto-read-only or full-auto) and the last acknowledged policy revision."));

        var session = await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        var result = await policies.ChangeAutonomyAsync(new(session.Id, session.ActorId, session.TenantId, mode, expectedRevision), cancellationToken);
        return result is { Outcome: AssistantSessionPolicyOutcome.Succeeded, State: { } state }
            ? AssistantApiResponse.Success(AssistantSessionPolicyResponse.From(state))
            : throw new AssistantRefusedException(Explain(result.Outcome, session.Id));
    }

    private static AssistantError Explain(AssistantSessionPolicyOutcome outcome, string sessionId) => outcome switch
    {
        AssistantSessionPolicyOutcome.StaleRevision => new("assistant.session.policy_stale", "The session policy changed since the expected revision. Read the session back before retrying.", 409),
        AssistantSessionPolicyOutcome.Busy => new("assistant.session.busy", "Finish or resolve the current work before changing the session autonomy.", 409),
        AssistantSessionPolicyOutcome.SessionClosed => new("assistant.session.closed", "The assistant session is closed or expired.", 409),
        AssistantSessionPolicyOutcome.InvalidMode => new(InvalidCode, "The requested autonomy mode is not defined."),
        AssistantSessionPolicyOutcome.NotFound => new("assistant.session.not_found", $"Assistant session '{sessionId}' was not found.", 404),
        _ => new("assistant.session.autonomy_unsupported", "The installed assistant session services cannot change the session autonomy.", 409)
    };
}
