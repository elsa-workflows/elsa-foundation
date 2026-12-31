namespace Elsa.Attention.Core;

public sealed record AttentionAggregationResult(
    DateTimeOffset GeneratedAt,
    IReadOnlyCollection<AttentionContributorResult> Contributors);

public sealed record AttentionContributorResult(
    string ContributorId,
    string DisplayName,
    AttentionContributorStatus Status,
    DateTimeOffset EvaluatedAt,
    int TotalCount,
    bool IsTruncated,
    IReadOnlyCollection<AttentionItem> Items,
    string? ErrorCode = null,
    string? Detail = null,
    AttentionDestination? DiagnosticDestination = null);

public enum AttentionContributorStatus
{
    Ready,
    Forbidden,
    Unavailable,
    TimedOut,
    Failed
}
