namespace Elsa.Workflows.Runtime.Core.Models;

internal enum ActivityExecutionStatus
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
