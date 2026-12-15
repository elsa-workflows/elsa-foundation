extern alias ActivityContracts;

using System.Text.Json;
using System.Text.Json.Serialization;
using Contracts = ActivityContracts::Elsa.Activities;

namespace Elsa.UserTasks;

public sealed record UserTaskActivityResult(
    [property: JsonPropertyName("taskId"), Contracts.Output(Key = "TaskId", Path = "taskId")] string TaskId,
    [property: JsonPropertyName("completionId")] string CompletionId,
    [property: JsonPropertyName("action"), Contracts.Output(Key = "Action", Path = "action")] string Action,
    [property: JsonPropertyName("data"), Contracts.Output(Key = "Data", Path = "data")] JsonElement Data);
