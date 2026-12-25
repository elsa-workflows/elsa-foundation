using System.Text.Json.Serialization;

namespace Elsa.Workflows.Runtime.Core.Models;

/// <summary>A lifecycle transition of an activity invocation (spec 1221 FR-024).</summary>
public enum ActivityLifecycleTransitionKind
{
    Scheduled,
    Started,
    Suspended,
    Resumed,
    Completed,
    Faulted,
    Cancelled,
    Superseded
}

/// <summary>
/// One lifecycle transition and the instance commit sequence that committed it, with the branch and path it ran on and,
/// for a background step whose inputs were refreshed, the input evaluation it ran on.
/// </summary>
public sealed record ActivityLifecycleStamp
{
    [JsonConstructor]
    public ActivityLifecycleStamp(
        ActivityLifecycleTransitionKind kind,
        long commitSequence,
        string? branchId = null,
        string? executionPathId = null,
        int? evaluation = null)
    {
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Lifecycle transition kind is not defined.");
        ArgumentOutOfRangeException.ThrowIfNegative(commitSequence);
        Kind = kind;
        CommitSequence = commitSequence;
        BranchId = branchId;
        ExecutionPathId = executionPathId;
        Evaluation = evaluation;
    }

    public ActivityLifecycleTransitionKind Kind { get; }
    public long CommitSequence { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BranchId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutionPathId { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Evaluation { get; }
}
