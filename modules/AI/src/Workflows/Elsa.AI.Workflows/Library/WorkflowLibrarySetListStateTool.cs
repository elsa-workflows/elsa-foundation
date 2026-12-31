using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;

namespace Elsa.AI.Workflows.Library;

/// <summary>Narrows, sorts or changes the columns of the visible workflow list: a reviewed, revertible change to the list page only.</summary>
internal sealed class WorkflowLibrarySetListStateTool(IAssistantToolAuthorizer authorizer) : WorkflowLibraryClientTool(authorizer)
{
    public const string ToolName = "workflow_library_set_list_state";
    internal const string Result = "workflows.list-state";
    internal static readonly string[] Columns = ["name", "id", "state", "folder", "location", "tags", "modified", "version", "favorite"];
    internal static readonly AssistantToolDescriptor Contract = Describe(ToolName, "Adjust workflow list",
        "Proposes a reviewed change to the visible workflow list only: its search, folder, tag filters, favorites-only, sort, publication filter or columns. " +
        "The list page applies it and the user can revert it; nothing is saved.",
        """{"type":"object","properties":{"search":{"type":["string","null"],"maxLength":256},"folderId":{"type":["string","null"],"maxLength":64},"favoritesOnly":{"type":"boolean"},"sort":{"type":"string","enum":["name","name-desc","modified"]},"publicationState":{"type":["string","null"],"enum":["published",null]},"tagFilters":{"type":"array","maxItems":16,"items":{"type":"object","required":["tagId"],"properties":{"tagId":{"type":"string","maxLength":64},"operator":{"type":"string","enum":["exists","any","all"]},"valueIds":{"type":"array","maxItems":32,"items":{"type":"string","maxLength":64}}},"additionalProperties":false}},"columns":{"type":"array","maxItems":9,"items":{"type":"string","enum":["name","id","state","folder","location","tags","modified","version","favorite"]}}},"additionalProperties":false}""",
        Result, "assistant.workflows.list-state-result");

    public override AssistantToolDescriptor Descriptor => Contract;
    protected override string ContextKind => WorkflowLibraryContext.LibraryKind;
    protected override string ResultType => Result;
    protected override string ChangeProperty => "change";

    protected override Task<(JsonObject? Change, object? Preview, AssistantResult<AssistantToolPreparation>? Failure)> FreezeAsync(WorkflowLibraryContext.Admitted page,
        JsonElement arguments, CancellationToken cancellationToken)
    {
        (JsonObject?, object?, AssistantResult<AssistantToolPreparation>?) Refuse(string message) =>
            (null, null, Failure("assistant.workflow.list_state_invalid", message + " Nothing was changed.", 400));
        if (!Only(arguments, "search", "folderId", "favoritesOnly", "sort", "publicationState", "tagFilters", "columns") || !arguments.EnumerateObject().Any())
            return Task.FromResult(Refuse("Name at least one of the list's search, folder, tag filters, favorites-only, sort, publication filter or columns."));
        var organizationOff = WorkflowAssistantSnapshot.Text(page.Content, "organization") == "disabled";
        // With organization disabled only ordinary list support remains: no folder, tag or favorite narrowing.
        if (organizationOff && (arguments.TryGetProperty("folderId", out _) || arguments.TryGetProperty("tagFilters", out _) || arguments.TryGetProperty("favoritesOnly", out _)))
            return Task.FromResult<(JsonObject?, object?, AssistantResult<AssistantToolPreparation>?)>((null, null,
                Failure("assistant.workflow.library_unavailable", "Workflow organization is disabled for this backend, so folder, tag and favorite filters are unavailable. Nothing was changed.", 503)));
        var change = new JsonObject();
        foreach (var property in arguments.EnumerateObject())
        {
            var value = property.Value;
            var ok = property.Name switch
            {
                "search" => value.ValueKind == JsonValueKind.Null || WorkflowAssistantSnapshot.String(value) is { Length: <= 256 },
                "folderId" => value.ValueKind == JsonValueKind.Null || WorkflowAssistantSnapshot.String(value) is { Length: > 0 and <= 64 },
                "favoritesOnly" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "sort" => WorkflowAssistantSnapshot.String(value) is "name" or "name-desc" or "modified",
                "publicationState" => value.ValueKind == JsonValueKind.Null || WorkflowAssistantSnapshot.String(value) is "published",
                "tagFilters" => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() <= 16 && value.EnumerateArray().All(filter =>
                    Only(filter, "tagId", "operator", "valueIds") && WorkflowAssistantSnapshot.Text(filter, "tagId") is { Length: > 0 and <= 64 }
                    && (!filter.TryGetProperty("operator", out var op) || WorkflowAssistantSnapshot.String(op) is "exists" or "any" or "all")
                    && (!filter.TryGetProperty("valueIds", out var values) || values.ValueKind == JsonValueKind.Array && values.GetArrayLength() <= 32
                        && values.EnumerateArray().All(item => WorkflowAssistantSnapshot.String(item) is { Length: > 0 and <= 64 }))),
                "columns" => value.ValueKind == JsonValueKind.Array && value.GetArrayLength() is > 0 and <= 9
                    && value.EnumerateArray().Select(WorkflowAssistantSnapshot.String).ToArray() is var names
                    && names.All(name => name is not null && Columns.Contains(name)) && names.Distinct().Count() == names.Length,
                _ => false
            };
            if (!ok) return Task.FromResult(Refuse($"The list's '{property.Name}' is not a supported value."));
            change[property.Name] = JsonNode.Parse(value.GetRawText());
        }
        var query = page.Content.GetProperty("query");
        var preview = new
        {
            kind = "list-state", status = "proposed", revision = page.Target.Revision, change,
            before = new { query, columns = page.Content.GetProperty("columns") },
            summary = "Change only the visible workflow list on this page; you can revert it. Nothing is saved."
        };
        return Task.FromResult<(JsonObject?, object?, AssistantResult<AssistantToolPreparation>?)>((change, preview, null));
    }
}
