namespace Elsa.UserTasks;

/// <param name="Retry">The journal was away. The activity schedules the job again, for as long as its task is open.</param>
internal sealed record UserTaskJobResult<T>(T? Value, bool Retry = false);
