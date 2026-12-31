using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.AI.Workflows.Library;

/// <summary>Moves visible workflows into a folder (or unfiled) as one atomic, idempotent set under folder-management authority.</summary>
internal sealed class WorkflowLibraryMoveToFolderTool(IEnumerable<IWorkflowLibraryCommands>? commands = null) : WorkflowLibraryServerTool(commands)
{
    public const string ToolName = "workflow_library_move_to_folder";
    internal static readonly AssistantToolDescriptor Contract = Describe(ToolName, "Move workflows to folder",
        "Proposes a reviewed move of visible workflows into one folder (folderId null: unfiled), applied to all of them or none. Needs folder-management permission.",
        """{"type":"object","required":["definitionIds","folderId"],"properties":{"definitionIds":{"type":"array","minItems":1,"maxItems":50,"items":{"type":"string","maxLength":128}},"folderId":{"type":["string","null"],"maxLength":64}},"additionalProperties":false}""",
        "workflows/design:manage");

    public override AssistantToolDescriptor Descriptor => Contract;

    protected override Task<AssistantResult<AssistantToolPreparation>> PrepareCoreAsync(IWorkflowLibraryCommands library, WorkflowLibraryActor actor,
        WorkflowLibraryPermissionFlags permissions, WorkflowLibraryContext.Admitted list, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!Only(arguments, "definitionIds", "folderId") || Targets(arguments, list) is not { } ids || !arguments.TryGetProperty("folderId", out var folder)
            || folder.ValueKind is not (JsonValueKind.String or JsonValueKind.Null) || folder.ValueKind == JsonValueKind.String && WorkflowAssistantSnapshot.String(folder) is not { Length: > 0 and <= 64 })
            return Task.FromResult(Failure("assistant.workflow.library_arguments_invalid", "Name visible workflows and one folder id (or null for unfiled); nothing was changed.", 400));
        if (!permissions.CanManageFolders)
            return Task.FromResult(Failure("assistant.workflow.permission_denied", "Folder-management permission is required to move workflows; nothing was changed.", 403));
        var folderId = folder.ValueKind == JsonValueKind.Null ? null : folder.GetString();
        return Task.FromResult(Prepared(list, ids.Select(id => $"{id}\0folder\0{folderId}"), new { definitionIds = ids, folderId, operationKey = NewKey("move") },
            new { kind = "folder", status = "proposed", targets = ids.Select(id => new { definitionId = id }), folderId,
                summary = "Move the listed workflows together; if any cannot move, none moves." }));
    }

    protected override async Task<(string Status, string Summary, JsonElement Data, IReadOnlyList<WorkflowLibraryTargetOutcome> Targets)> ExecuteCoreAsync(
        IWorkflowLibraryCommands library, WorkflowLibraryActor actor, JsonElement arguments, CancellationToken cancellationToken)
    {
        var ids = arguments.GetProperty("definitionIds").EnumerateArray().Select(id => id.GetString()!).ToArray();
        var folderId = arguments.GetProperty("folderId").ValueKind == JsonValueKind.Null ? null : arguments.GetProperty("folderId").GetString();
        var result = await library.MoveDefinitionsAsync(actor, ids, folderId, arguments.GetProperty("operationKey").GetString()!, cancellationToken);
        var outcomes = result.Value ?? ids.Select(id => new WorkflowLibraryTargetOutcome(id, result.Status, null, result.Message)).ToArray();
        var (status, targets) = Summarize(outcomes);
        var data = JsonSerializer.SerializeToElement(new { kind = "folder", status, folderId, targets }, options: JsonOptions);
        return (status, status == "applied" ? $"The workflow library moved all {ids.Length} workflow(s) and reread the result."
            : $"The workflow library moved nothing ({result.Status}): {result.Message}", data, outcomes);
    }
}
