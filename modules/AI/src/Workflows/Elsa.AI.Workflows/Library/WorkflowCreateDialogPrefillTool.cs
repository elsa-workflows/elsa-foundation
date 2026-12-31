using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.Workflows.Library;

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
