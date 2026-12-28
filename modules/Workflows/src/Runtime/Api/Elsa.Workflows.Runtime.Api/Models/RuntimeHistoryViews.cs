namespace Elsa.Workflows.Runtime.Api.Models;

/// <summary>Coverage describes retained evidence, independently of the run's current lifecycle status.</summary>
internal sealed record RuntimeHistoryCoverageView(string State, string? Limitation, string? PolicyId, int? PolicyVersion,
    IReadOnlyList<string> SupportedKinds, long FirstSequence, long LastSequence, long PurgedThroughSequence);

internal sealed record RuntimeHistoryPageView(RuntimeHistoryCoverageView Coverage, IReadOnlyList<RuntimeHistoryEventView> Items,
    long UpperSequence, long ScannedThroughSequence, int ScannedCount, string? NextContinuationToken,
    string? CatchUpToken, bool ScopeComplete, string? ScopeLimitation, DateTimeOffset ReadAt);

/// <summary>One retained event with the coverage of the history it was read from.</summary>
internal sealed record RuntimeHistoryEventDetailsView(RuntimeHistoryCoverageView Coverage, RuntimeHistoryEventView Event, DateTimeOffset ReadAt);

/// <summary>One committed observation. Events of the same commit share its ID and are ordered by their ordinal. An event of the run itself names no activity.</summary>
internal sealed record RuntimeHistoryEventView(string HistoryEventId, string WorkflowExecutionId, long Sequence, string Name,
    DateTimeOffset OccurredAt, DateTimeOffset RecordedAt, string? ActivityExecutionId, string? ExecutableNodeId,
    string? ParentActivityExecutionId, string CommitId, int CommitOrdinal, IReadOnlyDictionary<string, string> Metadata);
