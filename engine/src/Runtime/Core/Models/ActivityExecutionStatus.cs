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
    Recovered
}
