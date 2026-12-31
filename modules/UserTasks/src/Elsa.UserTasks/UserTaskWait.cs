using Elsa.Workflows.Runtime.Core.UserTasks;

namespace Elsa.UserTasks;

/// <summary>What <see cref="CreateUserTask"/> stores between its steps.</summary>
/// <param name="Opened">Whether the task is in the journal, so that people can answer it.</param>
/// <param name="CompletionId">The accepted answer that the activity is settling.</param>
/// <param name="Retry">Whether the activity waits before it settles again.</param>
public sealed record UserTaskWait(string TaskId, UserTaskCreation Request, bool Opened = false,
    string? CompletionId = null, bool Retry = false);
