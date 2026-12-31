using System.Text.Json;
using Elsa.AI.Workflows.Drafts;

namespace Elsa.AI.Workflows.Editing;

/// <summary>One operation as the model sent it. Its shape is checked; its target and values are not yet.</summary>
/// <param name="Index">The position in the batch.</param>
/// <param name="Kind">The operation's name in the tool contract, such as <c>set-root</c>.</param>
internal abstract record WorkflowBatchOperation(int Index, string Kind);

/// <summary>How the model names an activity: by exactly one of node id, ref of an earlier add, or display name.</summary>
internal sealed record WorkflowBatchActivityReference(string? Id, string? Ref, string? Name);

internal sealed record WorkflowBatchAdd(int Index, string Ref, string ActivityTypeKey, string Version, IReadOnlyList<string> ScopePath, string Slot,
    (double X, double Y)? Position) : WorkflowBatchOperation(Index, "add");
internal sealed record WorkflowBatchSetRoot(int Index, WorkflowBatchActivityReference Activity) : WorkflowBatchOperation(Index, "set-root");
internal sealed record WorkflowBatchPosition(int Index, WorkflowBatchActivityReference Activity, double X, double Y) : WorkflowBatchOperation(Index, "position");
internal sealed record WorkflowBatchSetProperty(int Index, WorkflowBatchActivityReference Activity, string Property, JsonElement? Literal,
    WorkflowAssistantSecretReference? Secret) : WorkflowBatchOperation(Index, "set-property");
internal sealed record WorkflowBatchUpdate(int Index, WorkflowBatchActivityReference Activity, string? DisplayName, string? Description, bool? CanStartWorkflow)
    : WorkflowBatchOperation(Index, "update");
internal sealed record WorkflowBatchRemove(int Index, WorkflowBatchActivityReference Activity) : WorkflowBatchOperation(Index, "remove");
internal sealed record WorkflowBatchConnect(int Index, WorkflowBatchActivityReference Source, WorkflowBatchActivityReference Target, string? SourcePort, string? TargetPort)
    : WorkflowBatchOperation(Index, "connect");
internal sealed record WorkflowBatchDisconnect(int Index, WorkflowBatchActivityReference Source, WorkflowBatchActivityReference Target, string? SourcePort)
    : WorkflowBatchOperation(Index, "disconnect");
