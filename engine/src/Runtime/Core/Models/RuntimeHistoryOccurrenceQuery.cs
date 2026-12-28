namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>A bounded read. Position is zero based within the admitted retained segment, not elapsed time.</summary>
internal sealed class RuntimeHistoryOccurrenceQuery
{
    public RuntimeHistoryOccurrenceQuery(string workflowExecutionId, int limit = 50, string? sequenceToken = null,
        long? position = null, string? anchorActivityExecutionId = null, string? activityExecutionId = null,
        bool includeDescendants = false, string? accessBinding = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowExecutionId);
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        if (position < 0) throw new ArgumentOutOfRangeException(nameof(position));
        if (position is not null && anchorActivityExecutionId is not null)
            throw new ArgumentException("Specify an ordinal or an exact occurrence anchor, not both.");
        if (anchorActivityExecutionId is not null) ArgumentException.ThrowIfNullOrWhiteSpace(anchorActivityExecutionId);
        if (activityExecutionId is not null) ArgumentException.ThrowIfNullOrWhiteSpace(activityExecutionId);
        if (includeDescendants && activityExecutionId is null)
            throw new ArgumentException("Descendant scope requires an exact activity execution.", nameof(includeDescendants));
        WorkflowExecutionId = workflowExecutionId; Limit = limit;
        SequenceToken = RuntimeStorePageRequest.ValidateContinuationToken(sequenceToken, nameof(sequenceToken));
        Position = position; AnchorActivityExecutionId = anchorActivityExecutionId;
        ActivityExecutionId = activityExecutionId; IncludeDescendants = includeDescendants; AccessBinding = accessBinding;
    }

    public string WorkflowExecutionId { get; }
    public int Limit { get; }
    public string? SequenceToken { get; }
    public long? Position { get; }
    public string? AnchorActivityExecutionId { get; }
    public string? ActivityExecutionId { get; }
    public bool IncludeDescendants { get; }
    public string? AccessBinding { get; }
}
