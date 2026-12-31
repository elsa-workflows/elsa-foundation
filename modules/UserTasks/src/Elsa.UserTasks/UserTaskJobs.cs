using Elsa.Workflows.Runtime.Core.UserTasks;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

internal static class UserTaskJobs
{
    /// <summary>Writes the task to the journal, tied to the wait of its activity.</summary>
    internal static readonly Activities.JobType<UserTaskCreation, UserTaskJobResult<bool>> Open = new("user-task.open");

    /// <summary>Reads the accepted answer that resumed the activity.</summary>
    internal static readonly Activities.JobType<UserTaskSignal, UserTaskJobResult<UserTaskResponse?>> Settle = new("user-task.settle");

    /// <summary>Closes the task of a cancelled activity.</summary>
    internal static readonly Activities.JobType<UserTaskSignal, Activities.ActivityUnit> Close = new("user-task.close");
}
