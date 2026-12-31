using Elsa.AI.Api.Authorization;
using Elsa.AI.Core.Feedback;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.Foundation.Identity.Authorization;
using MinimalEndpoints;

namespace Elsa.AI.Api.Feedback;

internal sealed class AssistantFeedbackApiRequest
{
    public string SessionId { get; set; } = string.Empty;
    public string? MessageId { get; set; }

    /// <summary>Above zero is positive, anything else negative.</summary>
    public int Rating { get; set; }

    public string? Comment { get; set; }
}

[Post("/_elsa/assistant/feedback")]
[RequirePermission(AssistantPermissionKeys.Use)]
internal sealed class PostFeedbackEndpoint(IAssistantSessionService sessions, IAssistantFeedbackService feedback)
    : ApiEndpoint<AssistantFeedbackApiRequest, AssistantApiResponse<AssistantFeedback>>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "Feedback";
        options.BodyMode = EndpointBodyMode.OptionalWithContentType;
    }

    public override async Task<AssistantApiResponse<AssistantFeedback>> HandleAsync(AssistantFeedbackApiRequest request, CancellationToken cancellationToken)
    {
        var session = await sessions.RequireOwnedAsync(HttpContext.User, request.SessionId, cancellationToken);
        if (!string.IsNullOrWhiteSpace(request.MessageId) && await sessions.FindMessageAsync(session.Id, request.MessageId, cancellationToken) is null)
            throw new AssistantRefusedException(new("assistant.message.not_found", $"Assistant message '{request.MessageId}' was not found in session '{session.Id}'.", 404));
        return AssistantApiResponse.Success(await feedback.AddAsync(new(AssistantProviderPrimitives.NewId(), session.Id, request.MessageId,
            request.Rating > 0 ? "positive" : "negative", request.Comment, session.ActorId, DateTimeOffset.UtcNow), cancellationToken));
    }
}
