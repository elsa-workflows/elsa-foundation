namespace Elsa.Workflows.Runtime.Api.Models;

internal sealed record ActivityExecutionBrowseEntryView(ActivityExecutionInspectionSummaryView Execution,
    long Position, string? PreviousActivityExecutionId, string? NextActivityExecutionId);

internal sealed record ActivityExecutionBrowsePageView(IReadOnlyList<ActivityExecutionBrowseEntryView> Items,
    long TotalCount, string? PreviousCursor, string? NextCursor);
