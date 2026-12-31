using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.AI.Workflows.Library;

/// <summary>Saves the visible list as a workflow library view: a new view under a client operation key, or the applied view
/// bound by its revision. Sharing needs view-sharing authority. A lost response is decided by rereading the view by its key.</summary>
internal sealed class WorkflowLibrarySaveViewTool(IEnumerable<IWorkflowLibraryCommands>? commands = null) : WorkflowLibraryServerTool(commands)
{
    public const string ToolName = "workflow_library_save_view";
    internal static readonly AssistantToolDescriptor Contract = Describe(ToolName, "Save library view",
        "Proposes saving the visible workflow list (its query and columns) as a library view: a new view by name, or the applied view (update: true), private or shared. Sharing needs view-sharing permission.",
        """{"type":"object","required":["name","shared"],"properties":{"name":{"type":"string","minLength":1,"maxLength":256},"shared":{"type":"boolean"},"update":{"type":"boolean"}},"additionalProperties":false}""",
        "workflows/design:read");

    public override AssistantToolDescriptor Descriptor => Contract;

    protected override Task<AssistantResult<AssistantToolPreparation>> PrepareCoreAsync(IWorkflowLibraryCommands library, WorkflowLibraryActor actor,
        WorkflowLibraryPermissionFlags permissions, WorkflowLibraryContext.Admitted list, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!Only(arguments, "name", "shared", "update") || WorkflowAssistantSnapshot.Text(arguments, "name") is not { Length: > 0 and <= 256 } name
            || !arguments.TryGetProperty("shared", out var sharedValue) || sharedValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || arguments.TryGetProperty("update", out var updateValue) && updateValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return Task.FromResult(Failure("assistant.workflow.library_arguments_invalid", "Name the view and say whether it is shared; nothing was changed.", 400));
        var shared = sharedValue.GetBoolean();
        var update = arguments.TryGetProperty("update", out var flag) && flag.GetBoolean();
        if (shared && !permissions.CanShareViews)
            return Task.FromResult(Failure("assistant.workflow.permission_denied", "View-sharing permission is required to save a shared view; nothing was changed.", 403));
        string? viewId = null, revision = null;
        if (update)
        {
            // An update is the applied view, bound by the revision the user sees; only a view the actor may edit.
            if (list.Content.GetProperty("view") is not { ValueKind: JsonValueKind.Object } view || !view.GetProperty("canEdit").GetBoolean())
                return Task.FromResult(Failure("assistant.workflow.library_clarify", "No view the actor may edit is applied to the list; save a new view instead. Nothing was changed.", 400));
            viewId = view.GetProperty("id").GetString(); revision = view.GetProperty("revision").GetString();
            if (string.IsNullOrWhiteSpace(viewId) || string.IsNullOrWhiteSpace(revision))
                return Task.FromResult(Failure("assistant.workflow.library_clarify", "The applied view has no identity or revision to update; save a new view instead. Nothing was changed.", 400));
        }
        var query = list.Content.GetProperty("query"); var columns = list.Content.GetProperty("columns");
        var key = update ? null : NewKey("view");
        return Task.FromResult(Prepared(list, [$"view\0{viewId}\0{revision}\0{list.Target.Revision}"],
            new { name, shared, viewId, revision, query, columns, operationKey = key },
            new { kind = "view", status = "proposed", name, shared, viewId, query, columns, ownerKind = shared ? "shared" : "private",
                summary = update ? "Save the visible list over the applied view." : "Save the visible list as a new view." }));
    }

    protected override async Task<(string Status, string Summary, JsonElement Data, IReadOnlyList<WorkflowLibraryTargetOutcome> Targets)> ExecuteCoreAsync(
        IWorkflowLibraryCommands library, WorkflowLibraryActor actor, JsonElement arguments, CancellationToken cancellationToken)
    {
        var query = arguments.GetProperty("query");
        var input = new WorkflowLibraryViewSave(arguments.GetProperty("name").GetString()!, new(
                WorkflowAssistantSnapshot.Text(query, "search"), WorkflowAssistantSnapshot.Text(query, "state") ?? "active", WorkflowAssistantSnapshot.Text(query, "folderId"),
                query.GetProperty("unfiled").GetBoolean(), query.GetProperty("includeDescendants").GetBoolean(),
                query.GetProperty("tagFilters").EnumerateArray().Select(filter => new WorkflowLibraryTagFilterSnapshot(filter.GetProperty("tagId").GetString()!,
                    filter.GetProperty("operator").GetString()!, filter.GetProperty("valueIds").EnumerateArray().Select(value => value.GetString()!).ToArray())).ToArray(),
                query.GetProperty("favoritesOnly").GetBoolean(), WorkflowAssistantSnapshot.Text(query, "sort") ?? "name", 50, WorkflowAssistantSnapshot.Text(query, "publicationState")),
            arguments.GetProperty("shared").GetBoolean(), arguments.GetProperty("columns").EnumerateArray().Select(column => column.GetString()!).ToArray(),
            WorkflowAssistantSnapshot.Text(arguments, "revision"));
        var viewId = WorkflowAssistantSnapshot.Text(arguments, "viewId"); var key = WorkflowAssistantSnapshot.Text(arguments, "operationKey");
        // The assistant creates only under a key, so a lost response can be resolved by rereading it; an update names its view.
        if (viewId is null && key is null)
            return ("refused", "The view change names neither an existing view nor an operation key for a new one; nothing was saved.",
                JsonSerializer.SerializeToElement(new { kind = "view", status = "refused", view = (object?)null, targets = Array.Empty<object>() }, options: JsonOptions), []);
        WorkflowLibraryCommandResult<WorkflowLibraryViewSnapshot> result;
        try { result = await library.SaveViewAsync(actor, viewId, input, key, cancellationToken); }
        catch (Exception) when (key is not null && !cancellationToken.IsCancellationRequested)
        {
            // The response was lost: an authoritative reread by the key decides whether the one view exists (ADR 0051).
            result = await library.FindViewByOperationKeyAsync(actor, key, cancellationToken);
            if (result is { Succeeded: true, Value: null }) result = new(WorkflowLibraryCommandStatus.Conflict, "The view save did not complete.");
        }
        var outcome = new WorkflowLibraryTargetOutcome(result.Value?.Id ?? viewId ?? "new-view", result.Status, result.Value?.Revision, result.Message);
        var status = result.Succeeded ? "applied" : "refused";
        var data = JsonSerializer.SerializeToElement(new
        {
            kind = "view", status, view = result.Value is { } view ? new { view.Id, view.Name, ownerKind = view.Shared ? "shared" : "private", view.Revision } : null,
            targets = new[] { new { outcome.DefinitionId, outcome.Status, outcome.Revision, outcome.Message } }
        }, options: JsonOptions);
        return (status, result.Succeeded ? $"The workflow library saved the view '{result.Value!.Name}' and reread it." : $"The view was not saved ({result.Status}): {result.Message}",
            data, [outcome]);
    }
}
