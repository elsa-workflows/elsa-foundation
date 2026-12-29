using System.Text.Json;
using System.Text.Json.Serialization;
using Activities = Elsa.Activities;

namespace Elsa.UserTasks;

public sealed record UserTaskActivityResult(
    [property: JsonPropertyName("taskId"), Activities.Output(Key = "TaskId", Path = "taskId")] string TaskId,
    [property: JsonPropertyName("completionId"), Activities.ActivityIgnore] string CompletionId,
    [property: JsonPropertyName("action"), Activities.Output(Key = "Action", Path = "action")] string Action,
    [property: JsonPropertyName("data"), Activities.Output(Key = "Data", Path = "data")] JsonElement Data);
