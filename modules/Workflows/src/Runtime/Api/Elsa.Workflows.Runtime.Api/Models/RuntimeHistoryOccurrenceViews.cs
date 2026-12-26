namespace Elsa.Workflows.Runtime.Api.Models;

/// <summary>All 64-bit ordering identities are decimal strings; clients must not round them.</summary>
public sealed record RuntimeHistoryOccurrenceCoverageView(string State, string LastSequence, string PurgedThroughSequence);

/// <summary>One exact occurrence at its first committed observation, which can be its end when the start was not retained.</summary>
public sealed record RuntimeHistoryOccurrenceView(string Position, string WorkflowExecutionId,
    string ActivityExecutionId, string HistoryEventId, string Sequence, string ObservationKind,
    DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string ExecutableNodeId,
    string? ParentActivityExecutionId, string? PreviousActivityExecutionId, string? NextActivityExecutionId);

/// <summary>
/// One coherent read. Counts and positions describe only the frozen retained segment. An unavailable window has no
/// token, count or items, and its reason is a closed code.
/// A complete page starts at the first activity of the run; a partial one gives the reason why it doesn't.
/// </summary>
public sealed record RuntimeHistoryOccurrencePageView(string State, string? Reason,
    RuntimeHistoryOccurrenceCoverageView Coverage, string UpperSequence, string RetainedAfterSequence,
    string? TotalCount, string? SelectedPosition, IReadOnlyList<RuntimeHistoryOccurrenceView> Items,
    string? SequenceToken, bool HasNewerHistory, DateTimeOffset ReadAt);
