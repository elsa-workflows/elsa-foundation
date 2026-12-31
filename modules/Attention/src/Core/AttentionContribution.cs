namespace Elsa.Attention.Core;

public sealed record AttentionContribution(
    AttentionContributionStatus Status,
    IReadOnlyCollection<AttentionItem> Items,
    int TotalCount,
    bool IsTruncated,
    string? ErrorCode = null,
    string? Detail = null,
    AttentionDestination? DiagnosticDestination = null)
{
    public static AttentionContribution Ready(
        IReadOnlyCollection<AttentionItem> items,
        int? totalCount = null,
        bool isTruncated = false) =>
        new(AttentionContributionStatus.Ready, items, totalCount ?? items.Count, isTruncated);

    public static AttentionContribution Unavailable(
        string errorCode,
        string? detail = null,
        AttentionDestination? diagnosticDestination = null) =>
        new(AttentionContributionStatus.Unavailable, [], 0, false, errorCode, detail, diagnosticDestination);
}

public enum AttentionContributionStatus
{
    Ready,
    Unavailable
}
