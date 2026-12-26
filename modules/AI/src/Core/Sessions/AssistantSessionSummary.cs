namespace Elsa.AI.Core.Sessions;

/// <summary>Preview: an owner's view of one recorded session, read without decoding its protected payloads.</summary>
/// <param name="PendingReviewCount">Proposals awaiting a review decision.</param>
/// <param name="RecoveryState">What recovery found that the owner should look at, or null when nothing needs attention; today only a reached session limit (<see cref="AssistantSessionRecoveryStates"/>).</param>
public sealed record AssistantSessionSummary(
    string Id,
    string? Title,
    AssistantSessionStatus Status,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ExpiresAt,
    int PendingReviewCount,
    string? RecoveryState);

/// <summary>Preview: one page of owner-scoped session summaries.</summary>
/// <param name="Next">The cursor for the next older page, or null when this page is the last.</param>
public sealed record AssistantSessionSummaryPage(IReadOnlyList<AssistantSessionSummary> Items, string? Next);

/// <summary>Preview: the values of <see cref="AssistantSessionSummary.RecoveryState"/>.</summary>
public static class AssistantSessionRecoveryStates
{
    /// <summary>The prefix of a session that reached a documented limit; the limit (<c>snapshots</c> or <c>bytes</c>) follows it.</summary>
    public const string LimitReachedPrefix = "limit-reached:";

    /// <summary>The recovery state a session with <paramref name="limitReached"/> reports, or null when nothing needs attention.</summary>
    public static string? Of(string? limitReached) => string.IsNullOrEmpty(limitReached) ? null : LimitReachedPrefix + limitReached;
}

/// <summary>
/// Preview: a recorded session's plain owner columns. Authorization reads them before anything decodes a payload,
/// hydrates the session or takes its ownership.
/// </summary>
public sealed record AssistantSessionOwner(string ActorId, string TenantId);

/// <summary>
/// Preview: an owner-scoped session list query. Actor and tenant filter first, then the optional workspace, then
/// the result is ordered by last update (newest first) and limited to <see cref="Take"/>, at most <see cref="MaxTake"/>.
/// </summary>
/// <param name="Before">An opaque cursor from <see cref="AssistantSessionSummaryPage.Next"/>; only older sessions are returned.</param>
public sealed record AssistantSessionOwnerQuery(string ActorId, string TenantId, string? Workspace = null, int Take = AssistantSessionOwnerQuery.DefaultTake, string? Before = null)
{
    public const int DefaultTake = 20;
    public const int MaxTake = 100;
}

/// <summary>Preview: the outcome of an owner-scoped session list query.</summary>
public sealed record AssistantSessionListResult(AssistantSessionQueryOutcome Outcome, AssistantSessionSummaryPage? Page)
{
    public static AssistantSessionListResult Unsupported { get; } = new(AssistantSessionQueryOutcome.Unsupported, null);

    public bool Succeeded => Outcome == AssistantSessionQueryOutcome.Succeeded;
}

/// <summary>Preview.</summary>
public enum AssistantSessionQueryOutcome
{
    /// <summary>The page holds the owner's sessions, already filtered, ordered and limited by the owning store.</summary>
    Succeeded,
    /// <summary>The installed session service cannot answer owner-scoped session queries. Nothing is returned.</summary>
    Unsupported
}
