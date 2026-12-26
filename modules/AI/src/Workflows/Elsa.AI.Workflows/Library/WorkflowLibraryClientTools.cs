using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.Workflows.Library;

/// <summary>
/// A reviewed change to a library page's own working state (spec 1193 FR-020, FR-023, FR-025): prepared against one
/// admitted client context and its client binding, reviewed in every mode, applied only by that page, and confirmed by a
/// receipt that repeats exactly the approved change. Nothing is persisted; the page keeps the change revertible.
/// </summary>
internal abstract class WorkflowLibraryClientTool(IAssistantToolAuthorizer authorizer) : IAssistantTool, IAssistantClientTool, IAssistantToolAuthorization
{
    protected static readonly JsonSerializerOptions JsonOptions = WorkflowLibraryContext.JsonOptions;

    public abstract AssistantToolDescriptor Descriptor { get; }
    protected abstract string ContextKind { get; }
    protected abstract string ResultType { get; }
    /// <summary>The property of the receipt's data that must repeat the frozen change.</summary>
    protected abstract string ChangeProperty { get; }

    protected static AssistantToolDescriptor Describe(string name, string displayName, string description, string schema, string resultType, string rendererId) =>
        new(name, displayName, description, AssistantToolMutability.Mutating, AssistantRisk.ReviewRequired, schema, ["workflows/design:read"], ["/workflows"])
        {
            ModuleId = WorkflowLibraryContext.ModuleId, ContractVersion = "1", ExecutionLocation = AssistantExecutionLocation.ClientWorkingState,
            ResultType = resultType, ResultSchemaVersion = "1", ResultRendererId = rendererId, DisclosureSourceId = WorkflowLibraryContext.ContextSourceId
        };

    public ValueTask<AssistantPolicyDecision> AuthorizeAsync(string actorId, string tenantId, AssistantResourceTarget? target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var type = WorkflowLibraryContext.ResourceTypeOf(ContextKind);
        return ValueTask.FromResult(target is null || target.ModuleId == WorkflowLibraryContext.ModuleId && target.ResourceType == type
            ? new AssistantPolicyDecision(true, [])
            : new AssistantPolicyDecision(false, [new("assistant.workflow.resource_required", "This tool changes only its own page's working state.")]));
    }

    public async Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var contexts = invocation.Context.Where(item => item.ContentType == ContextKind && item.Origin == AssistantContextOrigin.ClientSnapshot).ToArray();
        if (contexts.Length != 1 || !WorkflowLibraryContext.TryRead(contexts[0], out var page, out _))
            return Failure("assistant.workflow.page_context_required", "The page's admitted working state is required; nothing was changed.", 409);
        if (invocation.Client is not null && invocation.Client != page.Client)
            return Failure("assistant.workflow.client_mismatch", "The working state belongs to another page; nothing was changed.", 409);
        var host = await authorizer.AuthorizeAsync(Descriptor, invocation.ActorId, invocation.TenantId, page.Target, cancellationToken);
        if (!host.Allowed) return Failure("assistant.workflow.permission_denied", "Current workflow design read permission is required; nothing was changed.", 403);
        JsonElement arguments;
        try { arguments = JsonSerializer.SerializeToElement(invocation.Arguments, JsonOptions); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or JsonException)
        { return Failure("assistant.workflow.page_arguments_invalid", "The arguments must be JSON; nothing was changed.", 400); }
        var (change, preview, failure) = await FreezeAsync(page, arguments, cancellationToken);
        if (failure is not null) return failure;
        return AssistantResult<AssistantToolPreparation>.Success(new(page.Target, JsonSerializer.SerializeToElement(new { baseRevision = page.Target.Revision, change }, JsonOptions),
            AssistantRisk.ReviewRequired, new(ResultType, "1", JsonSerializer.SerializeToElement(preview, JsonOptions)), RequiresApproval: true) { Client = page.Client });
    }

    /// <summary>The validated, frozen change and its review preview, or the refusal naming what is wrong.</summary>
    protected abstract Task<(JsonObject? Change, object? Preview, AssistantResult<AssistantToolPreparation>? Failure)> FreezeAsync(WorkflowLibraryContext.Admitted page,
        JsonElement arguments, CancellationToken cancellationToken);

    public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantToolResult>.Failure("assistant.workflow.client_execution_required", "This change must be applied by the originating page.", 409));

    public Task<AssistantResult<AssistantToolResult>> CompleteAsync(AssistantPreparedToolInvocation invocation, AssistantClientAcknowledgement acknowledgement,
        CancellationToken cancellationToken = default)
    {
        var before = invocation.Target; var after = acknowledgement.After; var payload = acknowledgement.Result; var data = payload?.Data ?? default;
        var frozen = invocation.Arguments.TryGetProperty("change", out var change) ? change : default;
        if (acknowledgement.Outcome != AssistantClientOutcome.Applied || before is null || after is null || frozen.ValueKind != JsonValueKind.Object
            || before.ModuleId != WorkflowLibraryContext.ModuleId || before.ResourceType != WorkflowLibraryContext.ResourceTypeOf(ContextKind)
            || before.ModuleId != after.ModuleId || before.ResourceType != after.ResourceType || before.ResourceId != after.ResourceId
            || string.IsNullOrWhiteSpace(after.Revision) || after.Revision == before.Revision || after.Revision.Length > 256
            || invocation.Client != acknowledgement.Client || invocation.ApprovalDigest != acknowledgement.ApprovalDigest
            || payload is not { SchemaVersion: "1" } || payload.TypeId != ResultType || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("observed", out var observed) || observed.ValueKind != JsonValueKind.True
            || WorkflowAssistantSnapshot.Text(data, "revision") != after.Revision || WorkflowAssistantSnapshot.Text(data, "baseRevision") != before.Revision
            || !data.TryGetProperty(ChangeProperty, out var applied) || Canonical(applied) != Canonical(frozen)
            || WorkflowAssistantSnapshot.Text(data, "undoToken") is not { Length: > 0 and <= 256 } undoToken)
            return Task.FromResult(AssistantResult<AssistantToolResult>.Failure("assistant.workflow.observation_invalid",
                "The page did not confirm the exact approved change in its working state.", 409));
        // The admitted result repeats the server's frozen change, never the client's account of it.
        var admitted = new AssistantPayload(ResultType, "1", JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["revision"] = after.Revision, ["baseRevision"] = before.Revision, [ChangeProperty] = frozen, ["undoToken"] = undoToken, ["observed"] = true
        }, JsonOptions));
        var observedTarget = new AssistantResourceTarget(before.ModuleId, before.ResourceType, before.ResourceId, after.Revision);
        return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true,
            "The originating page applied the approved change to its working state, where the user can revert it. Nothing was saved.", admitted)
        { Receipt = new(invocation.InvocationId, before, observedTarget, AssistantEffectScope.ClientWorkingState, admitted) }));
    }

    protected static AssistantResult<AssistantToolPreparation> Failure(string code, string message, int status) => AssistantResult<AssistantToolPreparation>.Failure(code, message, status);

    protected static bool Only(JsonElement value, params string[] names) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().All(property => names.Contains(property.Name, StringComparer.Ordinal));

    private static string Canonical(JsonElement value) => JsonNode.Parse(value.GetRawText()) is { } node ? Sort(node).ToJsonString() : "null";

    private static JsonNode Sort(JsonNode node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => KeyValuePair.Create(pair.Key, pair.Value is null ? null : Sort(pair.Value.DeepClone())))),
        JsonArray array => new JsonArray(array.Select(item => item is null ? null : Sort(item.DeepClone())).ToArray()),
        _ => node.DeepClone()
    };
}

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

/// <summary>Prefills the open new-workflow dialog: name, description, and a root activity from the authorized catalog or a
/// Reusable Workflow Template the dialog lists. Creating the definition remains the user's explicit Create action.</summary>
internal sealed class WorkflowCreateDialogPrefillTool(IAssistantToolAuthorizer authorizer, IEnumerable<IActivityAuthoringCatalog>? catalogs = null,
    ILogger<WorkflowCreateDialogPrefillTool>? logger = null) : WorkflowLibraryClientTool(authorizer)
{
    public const string ToolName = "workflow_create_dialog_prefill";
    internal const string Result = "workflows.create-dialog-prefill";
    internal static readonly AssistantToolDescriptor Contract = Describe(ToolName, "Prefill new workflow",
        "Proposes reviewed values for the open new-workflow dialog only: name, description, and either a root activity version from the workflow.catalog " +
        "or a template the dialog lists. The user still creates the workflow with the dialog's own Create action.",
        """{"type":"object","required":["name"],"properties":{"name":{"type":"string","minLength":1,"maxLength":256},"description":{"type":"string","maxLength":2000},"rootActivityVersionId":{"type":"string","maxLength":256},"templateId":{"type":"string","maxLength":128}},"additionalProperties":false}""",
        Result, "assistant.workflows.create-dialog-result");

    public override AssistantToolDescriptor Descriptor => Contract;
    protected override string ContextKind => WorkflowLibraryContext.CreateDialogKind;
    protected override string ResultType => Result;
    protected override string ChangeProperty => "change";

    protected override async Task<(JsonObject? Change, object? Preview, AssistantResult<AssistantToolPreparation>? Failure)> FreezeAsync(WorkflowLibraryContext.Admitted page,
        JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!Only(arguments, "name", "description", "rootActivityVersionId", "templateId") || WorkflowAssistantSnapshot.Text(arguments, "name") is not { Length: > 0 and <= 256 } name
            || arguments.TryGetProperty("description", out var description) && WorkflowAssistantSnapshot.String(description) is not { Length: <= 2000 })
            return (null, null, Failure("assistant.workflow.create_dialog_invalid", "A name (and optionally a description) is required; nothing was changed.", 400));
        var root = WorkflowAssistantSnapshot.Text(arguments, "rootActivityVersionId"); var template = WorkflowAssistantSnapshot.Text(arguments, "templateId");
        if (root is not null && template is not null)
            return (null, null, Failure("assistant.workflow.create_dialog_invalid", "Choose a root activity or a template, not both; nothing was changed.", 400));
        string? rootName = null, templateName = null;
        if (root is not null)
        {
            // The root comes from the owner's current authorized catalog, read for this preparation: only an addable entry.
            var catalog = await WorkflowActivityCatalog.ReadAsync(catalogs, cancellationToken, logger);
            if (catalog.Status != WorkflowActivityCatalog.Status.Available)
                return (null, null, Failure("assistant.workflow.catalog_unavailable", catalog.Reason ?? "The activity catalog is unavailable; nothing was changed.", 503));
            var entry = catalog.Entries.SingleOrDefault(item => item.ActivityVersionId == root);
            if (entry is not { Available: true })
                return (null, null, Failure("assistant.workflow.create_dialog_clarify", "That root activity is not an available catalog entry; ask which activity to start with. Nothing was changed.", 400));
            rootName = entry.DisplayName;
        }
        if (template is not null)
        {
            var listed = page.Content.GetProperty("templates").EnumerateArray().FirstOrDefault(item => WorkflowAssistantSnapshot.Text(item, "id") == template);
            if (listed.ValueKind != JsonValueKind.Object)
                return (null, null, Failure("assistant.workflow.create_dialog_clarify", "That template is not listed in the open dialog; ask which template to use. Nothing was changed.", 400));
            templateName = WorkflowAssistantSnapshot.Text(listed, "name");
        }
        var change = new JsonObject { ["name"] = name.Trim() };
        if (arguments.TryGetProperty("description", out _)) change["description"] = WorkflowAssistantSnapshot.Text(arguments, "description");
        if (root is not null) change["rootActivityVersionId"] = root;
        if (template is not null) change["templateId"] = template;
        var preview = new
        {
            kind = "create-dialog", status = "proposed", revision = page.Target.Revision, change, rootDisplayName = rootName, templateName,
            summary = "Fill in the open New workflow dialog. Creating the workflow remains your Create action."
        };
        return (change, preview, null);
    }
}
