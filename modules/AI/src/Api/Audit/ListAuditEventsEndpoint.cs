using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Audit;

/// <param name="SessionId">Narrows the caller's events to one session.</param>
/// <param name="Take">At most this many events; 100 when absent.</param>
internal sealed record AssistantAuditQueryRequest(string? SessionId = null, int? Take = null);

/// <summary>The caller's own audit events. A reader that can't filter by owner is refused: reading everyone's events is no fallback.</summary>
[Get("/_elsa/assistant/audit")]
[RequirePermission(AssistantPermissionKeys.Audit)]
internal sealed class ListAuditEventsEndpoint(IAssistantSessionService sessions, IAssistantAuditReader audit)
    : ApiEndpoint<AssistantAuditQueryRequest, AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "Audit";
        options.StrictTypedParsing = true;
    }

    public override async Task<AssistantApiResponse<IReadOnlyCollection<AssistantAuditEvent>>> HandleAsync(AssistantAuditQueryRequest request, CancellationToken cancellationToken)
    {
        if (request.SessionId is not null)
            await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        var owner = HttpContext.User.RequireAssistantCaller();
        var result = await audit.ListOwnedAsync(
            new(owner.ActorId, owner.TenantId, request.SessionId, Math.Clamp(request.Take ?? 100, 1, AssistantAuditOwnerQuery.MaxTake)), cancellationToken);
        return result.Succeeded
            ? AssistantApiResponse.Success<IReadOnlyCollection<AssistantAuditEvent>>(result.Events)
            : throw new AssistantRefusedException(new("assistant.audit.query_unsupported", "The installed assistant audit reader cannot answer owner-scoped audit queries.", 409));
    }
}
