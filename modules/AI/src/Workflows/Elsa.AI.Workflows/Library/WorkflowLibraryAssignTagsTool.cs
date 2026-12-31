using System.Text;
using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.AI.Workflows.Library;

/// <summary>Assigns and removes tags on visible workflows, each target bound by its organization revision. A tag that does not
/// exist is created explicitly, under tag-management authority and a client operation key, and shown as a creation in review.</summary>
internal sealed class WorkflowLibraryAssignTagsTool(IEnumerable<IWorkflowLibraryCommands>? commands = null) : WorkflowLibraryServerTool(commands)
{
    public const string ToolName = "workflow_library_assign_tags";
    internal static readonly AssistantToolDescriptor Contract = Describe(ToolName, "Tag workflows",
        "Proposes a reviewed tag change for visible workflows in the library: add or remove tags (by name; a controlled tag's value by name). " +
        "A tag that does not exist is created as a marker tag first, which needs tag-management permission and is shown in the review. Reports one outcome per workflow.",
        """{"type":"object","required":["definitionIds"],"properties":{"definitionIds":{"type":"array","minItems":1,"maxItems":50,"items":{"type":"string","maxLength":128}},"add":{"type":"array","maxItems":16,"items":{"type":"object","required":["tag"],"properties":{"tag":{"type":"string","maxLength":256},"value":{"type":"string","maxLength":256}},"additionalProperties":false}},"remove":{"type":"array","maxItems":16,"items":{"type":"object","required":["tag"],"properties":{"tag":{"type":"string","maxLength":256},"value":{"type":"string","maxLength":256}},"additionalProperties":false}}},"additionalProperties":false}""",
        "workflows/design/tag-assignments:manage");

    public override AssistantToolDescriptor Descriptor => Contract;

    protected override async Task<AssistantResult<AssistantToolPreparation>> PrepareCoreAsync(IWorkflowLibraryCommands library, WorkflowLibraryActor actor,
        WorkflowLibraryPermissionFlags permissions, WorkflowLibraryContext.Admitted list, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!Only(arguments, "definitionIds", "add", "remove") || Targets(arguments, list) is not { } ids)
            return Failure("assistant.workflow.library_arguments_invalid", "Name between 1 and 50 distinct workflows from the visible list; nothing was changed.", 400);
        var add = Changes(arguments, "add"); var remove = Changes(arguments, "remove");
        if (add is null || remove is null || add.Count + remove.Count == 0)
            return Failure("assistant.workflow.library_arguments_invalid", "Name at least one tag to add or remove, each as {tag, value?}; nothing was changed.", 400);
        if (!permissions.CanAssignTags)
            return Failure("assistant.workflow.permission_denied", "Tag assignment permission is required to change workflow tags; nothing was changed.", 403);
        // Each named tag is looked up by its own name, never by the first page of the catalog: the library searches by the
        // normalized name's prefix, ordered by normalized name, so the exact name is the first of its matches.
        var found = new Dictionary<string, WorkflowLibraryTagSnapshot?>(StringComparer.Ordinal);
        foreach (var name in add.Select(item => item.Tag).Concat(remove.Select(item => item.Tag)))
        {
            var normalized = Normalize(name);
            if (found.ContainsKey(normalized)) continue;
            var page = await library.ListTagsAsync(actor, name, cancellationToken);
            if (!page.Succeeded || page.Value is null) return Outcome(page.Status, page.Message);
            var exact = page.Value.Where(tag => Same(tag.Name, name)).ToArray();
            if (exact.Length > 1) return Failure("assistant.workflow.library_clarify", $"Several tags are named '{name}'; ask which one. Nothing was changed.", 400);
            found[normalized] = exact.SingleOrDefault();
        }
        var frozenAdd = new List<object>(); var frozenRemove = new List<object>(); var creates = new List<object>(); var preview = new List<object>();
        // The same tag (or tag value) named twice, in any letter case or Unicode form, is one change, and a new tag is created once.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value, adding) in add.Select(item => (item.Tag, item.Value, true)).Concat(remove.Select(item => (item.Tag, item.Value, false))))
        {
            var identity = (adding ? "+" : "-") + Normalize(name) + "\0" + (value is null ? "" : Normalize(value));
            if (!seen.Add(identity)) continue;
            if (seen.Contains((adding ? "-" : "+") + identity[1..]))
                return Failure("assistant.workflow.library_clarify", $"The tag '{name}' is both added and removed; ask which is meant. Nothing was changed.", 400);
            var existing = found[Normalize(name)];
            if (existing is null)
            {
                // Only an assignment may create, only a marker tag, and only under tag-management authority.
                if (!adding) return Failure("assistant.workflow.library_not_found", $"No tag named '{name}' exists to remove; nothing was changed.", 404);
                if (value is not null)
                    return Failure("assistant.workflow.library_clarify", $"The controlled tag '{name}' does not exist. Create it with its values in the library first; nothing was changed.", 400);
                if (!permissions.CanManageTags)
                    return Failure("assistant.workflow.permission_denied", $"The tag '{name}' does not exist, and creating it needs tag-management permission; nothing was changed.", 403);
                var key = NewKey("tag");
                creates.Add(new { name, operationKey = key });
                frozenAdd.Add(new { tagId = (string?)null, valueId = (string?)null, create = key });
                preview.Add(new { change = "create-and-add", tag = name, value = (string?)null });
                continue;
            }
            var tag = existing;
            string? valueId = null;
            if (tag.Mode == "controlled")
            {
                var values = tag.Values.Where(candidate => Same(candidate.Name, value)).ToArray();
                if (value is null || values.Length != 1)
                    return Failure("assistant.workflow.library_clarify", $"Choose one existing value of the controlled tag '{tag.Name}'; nothing was changed.", 400);
                valueId = values[0].Id;
            }
            else if (value is not null)
                return Failure("assistant.workflow.library_clarify", $"The marker tag '{tag.Name}' takes no value; nothing was changed.", 400);
            (adding ? frozenAdd : frozenRemove).Add(new { tagId = tag.Id, valueId, create = (string?)null });
            preview.Add(new { change = adding ? "add" : "remove", tag = tag.Name, value });
        }
        // Each target is bound by its current organization revision: a later change makes that target a conflict, never an overwrite.
        var targets = new List<object>(); var revisions = new List<string>();
        foreach (var id in ids)
        {
            var organization = await library.GetOrganizationAsync(actor, id, cancellationToken);
            if (!organization.Succeeded || organization.Value is null) return Outcome(organization.Status, organization.Message);
            targets.Add(new { definitionId = id, revision = organization.Value.Revision });
            revisions.Add($"{id}\0{organization.Value.Revision}");
        }
        return Prepared(list, revisions,
            new { targets, add = frozenAdd, remove = frozenRemove, creates, operationKey = NewKey("tags") },
            new { kind = "tags", status = "proposed", targets, changes = preview, createsTags = creates.Count,
                summary = creates.Count == 0 ? "Change tags on the listed workflows." : "Create the named tag(s) first, then change tags on the listed workflows." });
    }

    protected override async Task<(string Status, string Summary, JsonElement Data, IReadOnlyList<WorkflowLibraryTargetOutcome> Targets)> ExecuteCoreAsync(
        IWorkflowLibraryCommands library, WorkflowLibraryActor actor, JsonElement arguments, CancellationToken cancellationToken)
    {
        var created = new Dictionary<string, string>(StringComparer.Ordinal);
        var creations = new List<object>();
        foreach (var create in arguments.GetProperty("creates").EnumerateArray())
        {
            var key = create.GetProperty("operationKey").GetString()!; var name = create.GetProperty("name").GetString()!;
            WorkflowLibraryCommandResult<WorkflowLibraryTagSnapshot> result;
            try { result = await library.CreateTagAsync(actor, new(name), key, cancellationToken); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The response was lost: an authoritative reread by the key decides whether the one tag exists (ADR 0051).
                result = await library.FindTagByOperationKeyAsync(actor, key, cancellationToken);
                if (result is { Succeeded: true, Value: null }) result = new(WorkflowLibraryCommandStatus.Conflict, "The tag creation did not complete.");
            }
            creations.Add(new { name, status = result.Status, tagId = result.Value?.Id, result.Message });
            if (!result.Succeeded || result.Value is null)
            {
                // An earlier creation in this change is persisted, so the change is partial; otherwise nothing changed. Every
                // frozen target says it was not changed, so the outcome (and the receipt's after-revision) names them all.
                var stopped = created.Count == 0 ? "refused" : "partial";
                var untouched = arguments.GetProperty("targets").EnumerateArray().Select(target => new WorkflowLibraryTargetOutcome(
                    target.GetProperty("definitionId").GetString()!, NotApplied, target.GetProperty("revision").GetString(),
                    $"Not changed: creating the tag '{name}' was {result.Status}.")).ToArray();
                var (_, targetData) = Summarize(untouched);
                var none = JsonSerializer.SerializeToElement(new { kind = "tags", status = stopped, creations, targets = targetData }, options: JsonOptions);
                return (stopped, $"Creating the tag '{name}' was {result.Status}: {result.Message} No workflow tags were changed on "
                    + string.Join(", ", untouched.Select(outcome => outcome.DefinitionId)) + ".", none, untouched);
            }
            created[key] = result.Value.Id;
        }
        WorkflowLibraryTagReference Reference(JsonElement item) => item.GetProperty("create").GetString() is { } key
            ? new(created[key]) : new(item.GetProperty("tagId").GetString()!, item.TryGetProperty("valueId", out var value) ? value.GetString() : null);
        var edit = new WorkflowLibraryTagEdit(
            arguments.GetProperty("targets").EnumerateArray().Select(target => new WorkflowLibraryRevisionTarget(target.GetProperty("definitionId").GetString()!, target.GetProperty("revision").GetString()!)).ToArray(),
            arguments.GetProperty("add").EnumerateArray().Select(Reference).ToArray(), arguments.GetProperty("remove").EnumerateArray().Select(Reference).ToArray(),
            arguments.GetProperty("operationKey").GetString()!);
        var edited = await library.EditTagsAsync(actor, edit, cancellationToken);
        var outcomes = edited.Succeeded && edited.Value is not null ? edited.Value
            : edit.Targets.Select(target => new WorkflowLibraryTargetOutcome(target.DefinitionId, edited.Status, null, edited.Message)).ToArray();
        var (status, targets) = Summarize(outcomes);
        // A created tag is a persisted effect even when no assignment applied.
        if (status == "refused" && created.Count > 0) status = "partial";
        var data = JsonSerializer.SerializeToElement(new { kind = "tags", status, creations, targets }, options: JsonOptions);
        return (status, Describe(status, outcomes.Count(outcome => outcome.Status == WorkflowLibraryCommandStatus.Applied), outcomes.Count, "applied the change"), data, outcomes);
    }

    private static List<(string Tag, string? Value)>? Changes(JsonElement arguments, string property)
    {
        var result = new List<(string, string?)>();
        if (!arguments.TryGetProperty(property, out var items)) return result;
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > 16) return null;
        foreach (var item in items.EnumerateArray())
        {
            if (!Only(item, "tag", "value") || WorkflowAssistantSnapshot.Text(item, "tag") is not { Length: > 0 and <= 256 } tag) return null;
            var value = WorkflowAssistantSnapshot.Text(item, "value");
            if (item.TryGetProperty("value", out var raw) && raw.ValueKind != JsonValueKind.Null && value is not { Length: > 0 and <= 256 }) return null;
            result.Add((tag.Trim(), value?.Trim()));
        }
        return result;
    }

    // The library compares tag and value names by their normalized form (NFKC, upper invariant).
    private static string Normalize(string value) => value.Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
    private static bool Same(string? left, string? right) => left is not null && right is not null && string.Equals(Normalize(left), Normalize(right), StringComparison.Ordinal);
}
