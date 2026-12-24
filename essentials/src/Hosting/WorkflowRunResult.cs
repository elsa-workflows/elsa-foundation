namespace Elsa.Hosting;

/// <summary>How far a run came.</summary>
/// <param name="RunId">The run's id in Elsa.</param>
/// <param name="Status">Whether it ended, and how.</param>
/// <param name="Output">What the workflow returned, once it completed.</param>
/// <param name="Fault">Why it faulted.</param>
public sealed record WorkflowRunResult<TResult>(string RunId, WorkflowRunStatus Status, TResult? Output, string? Fault);

/// <summary>Whether a run ended, and how.</summary>
public enum WorkflowRunStatus
{
    /// <summary>It ran to its end.</summary>
    Completed,

    /// <summary>It waits for something, such as an event or a timer.</summary>
    Suspended,

    /// <summary>It ended with an error.</summary>
    Faulted,

    /// <summary>It was cancelled.</summary>
    Cancelled
}
