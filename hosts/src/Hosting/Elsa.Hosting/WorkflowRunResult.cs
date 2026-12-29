namespace Elsa.Hosting;

/// <summary>How far a run came.</summary>
public record WorkflowRunResult
{
    /// <summary>The run's id in Elsa. When nothing was started, the id of the run that is active.</summary>
    public required string RunId { get; init; }

    /// <summary>Whether a run started, and how it ended.</summary>
    public required WorkflowRunStatus Status { get; init; }

    /// <summary>Why it faulted.</summary>
    public string? Fault { get; init; }
}

/// <summary>How far a run came, and what it returned.</summary>
public sealed record WorkflowRunResult<TResult> : WorkflowRunResult
{
    /// <summary>What the workflow returned, once it completed.</summary>
    public TResult? Output { get; init; }
}

/// <summary>Whether a run started, and how it ended.</summary>
public enum WorkflowRunStatus
{
    /// <summary>It ran to its end.</summary>
    Completed,

    /// <summary>It waits for something, such as an event or a timer.</summary>
    Suspended,

    /// <summary>It ended with an error.</summary>
    Faulted,

    /// <summary>It was cancelled.</summary>
    Cancelled,

    /// <summary>Nothing was started, because the workflow's activation strategy does not allow a run beside the active one.</summary>
    AlreadyRunning
}
