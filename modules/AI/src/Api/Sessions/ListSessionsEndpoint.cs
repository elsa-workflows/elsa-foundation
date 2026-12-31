using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Sessions;

/// <summary>Preview: which of the caller's own sessions to list. Nothing in it can select another owner.</summary>
/// <param name="Workspace">Narrows the sessions to one workspace.</param>
/// <param name="Take">At most this many sessions, 1 to 100; 20 when absent.</param>
/// <param name="Before">The <c>next</c> cursor of a previous page; only older sessions are returned.</param>
internal sealed record AssistantSessionListQueryRequest(string? Workspace = null, int? Take = null, string? Before = null);

/// <summary>Preview: the caller's own sessions. The store filters by owner before it orders and limits.</summary>
[Get("/_elsa/assistant/sessions")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class ListSessionsEndpoint(IAssistantSessionService sessions) : ApiEndpoint<AssistantSessionListQueryRequest, AssistantApiResponse<AssistantSessionListResponse>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "ListSessions";
        options.StrictTypedParsing = true;
    }

    public override async Task<AssistantApiResponse<AssistantSessionListResponse>> HandleAsync(AssistantSessionListQueryRequest request, CancellationToken cancellationToken)
    {
        var owner = HttpContext.User.RequireAssistantCaller();
        var result = await ListAsync(new(owner.ActorId, owner.TenantId, string.IsNullOrWhiteSpace(request.Workspace) ? null : request.Workspace,
            Math.Clamp(request.Take ?? AssistantSessionOwnerQuery.DefaultTake, 1, AssistantSessionOwnerQuery.MaxTake), request.Before), cancellationToken);
        return result is { Succeeded: true, Page: { } page }
            ? AssistantApiResponse.Success(new AssistantSessionListResponse(page.Items.Select(AssistantSessionSummaryResponse.From).ToList(), page.Next))
            : throw new AssistantRefusedException(new("assistant.session.query_unsupported", "The installed assistant session service cannot answer owner-scoped session queries.", 409));
    }

    private async Task<AssistantSessionListResult> ListAsync(AssistantSessionOwnerQuery query, CancellationToken cancellationToken)
    {
        try
        {
            return await sessions.ListOwnedAsync(query, cancellationToken);
        }
        catch (ArgumentException) when (query.Before is not null)
        {
            throw new AssistantRefusedException(new("assistant.session.cursor_invalid", "The before cursor is not one this server issued."));
        }
    }
}
