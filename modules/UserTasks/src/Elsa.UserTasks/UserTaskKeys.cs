using Elsa.Serialization.Core;

namespace Elsa.UserTasks;

internal static class UserTaskKeys
{
    internal const string Prefix = "user-task";

    /// <summary>The same for every delivery of one workflow step, so that a repeated step finds the task it already made.</summary>
    internal static string Identity(string runId, string effectKey) =>
        "t" + JsonHashInput.Hash(new[] { Prefix, runId, effectKey })[1..];

    /// <summary>The event that tells the workflow about an accepted answer.</summary>
    internal static string Answer(string taskId) => $"{Prefix}:{taskId}";
}
