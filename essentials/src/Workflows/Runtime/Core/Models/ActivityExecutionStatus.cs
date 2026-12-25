namespace Elsa.Workflows.Runtime.Core.Models;

public enum ActivityExecutionStatus
{
    Scheduled,
    Running,
    Waiting,
    Suspended,
    Completed,
    Faulted,
    Cancelled,
    Recovered,
    /// <summary>A terminal historical source replaced by a distinct activity execution.</summary>
    Superseded
}
