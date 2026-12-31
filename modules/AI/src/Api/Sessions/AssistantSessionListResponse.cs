using Elsa.AI.Core.Sessions;

namespace Elsa.AI.Api.Sessions;

/// <summary>Preview: one page of the caller's own sessions, newest first.</summary>
/// <param name="Next">The cursor for the next older page, or null when this page is the last.</param>
internal sealed record AssistantSessionListResponse(IReadOnlyCollection<AssistantSessionSummaryResponse> Items, string? Next);

/// <summary>Preview: one of the caller's sessions, as the owning store summarizes it.</summary>
internal sealed record AssistantSessionSummaryResponse(
    string Id,
    string? Title,
    string Status,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt,
    int PendingReviewCount,
    string? RecoveryState)
{
    public static AssistantSessionSummaryResponse From(AssistantSessionSummary summary) => new(
        summary.Id, summary.Title, summary.Status.ToWireName(), summary.UpdatedAt, summary.ExpiresAt, summary.PendingReviewCount, summary.RecoveryState);
}
