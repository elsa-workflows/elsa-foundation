using System.Text.Json.Serialization;
using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Sessions;

internal sealed record AssistantSessionDetailsResponse(
    string SessionId,
    string Status,
    string? Title,
    IReadOnlyCollection<AssistantContextAttachmentResponse> ContextAttachments,
    IReadOnlyCollection<AssistantMessageViewModelResponse> Messages)
{
    /// <summary>Preview: the policy in force; absent only when the installed services can't read it back.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AssistantSessionPolicyResponse? Policy { get; init; }

    /// <summary>
    /// Preview (#3441): the documented limit the session reached (<c>snapshots</c> or <c>bytes</c>); omitted when it reached none.
    /// A client offers to continue in a new, linked session.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LimitReached { get; init; }
}

[Get("/_elsa/assistant/sessions/{sessionId}")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class GetSessionEndpoint(IAssistantSessionService sessions, IAssistantSessionPolicyService policies)
    : ApiEndpoint<AssistantSessionRouteRequest, AssistantApiResponse<AssistantSessionDetailsResponse>>
{
    public override void Configure(ApiEndpointOptions options) => options.Operation = "GetSession";

    public override async Task<AssistantApiResponse<AssistantSessionDetailsResponse>> HandleAsync(AssistantSessionRouteRequest request, CancellationToken cancellationToken)
    {
        var session = await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        var context = await sessions.ListContextAsync(session.Id, cancellationToken);
        var messages = await sessions.ListMessagesAsync(session.Id, cancellationToken);
        return AssistantApiResponse.Success(new AssistantSessionDetailsResponse(session.Id, session.Status.ToWireName(), session.Title,
            context.Select(AssistantContextAttachmentResponse.From).ToList(),
            messages.Where(IsShown).Select(AssistantMessageViewModelResponse.From).ToList())
        {
            Policy = await policies.ReadBackAsync(session, cancellationToken),
            LimitReached = session.LimitReached
        });
    }

    // An empty assistant message with a disclosure history only records what the provider was told.
    private static bool IsShown(AssistantMessage message) =>
        message.Role != AssistantMessageRole.Assistant || message.Content.Length > 0 || message.DisclosureHistory is null;
}
