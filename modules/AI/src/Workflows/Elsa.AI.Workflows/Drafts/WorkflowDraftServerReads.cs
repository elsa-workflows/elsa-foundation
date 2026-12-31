using System.Text.Json;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Editing;
using Elsa.Workflows.Design.Core.Contracts;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.Workflows.Drafts;

/// <summary>What the server itself tells the model about an open draft: the activity catalog and what the actor may do with the draft.</summary>
internal sealed class WorkflowDraftServerReads(
    IAssistantToolAuthorizer authorizer,
    IAssistantPolicyEvaluator policies,
    IEnumerable<IWorkflowDefinitionAuthorizer>? resourceAuthorizers,
    IEnumerable<IActivityAuthoringCatalog>? catalogs,
    ILogger? logger)
{
    internal const string PermissionsContentType = "workflow.permissions";
    internal const string WithheldDiagnostic = "assistant.workflow.server_read_withheld";
    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);

    /// <summary>
    /// The owner's current catalog as an attachment, or null when the session's host policy does not admit the kind (no
    /// read is made then). A missing, ambiguous or failing owner adds an optional diagnostic.
    /// </summary>
    public async Task<AssistantContextAttachment?> ReadCatalogAsync(AssistantSession session, ICollection<AssistantContributionDiagnostic> diagnostics,
        CancellationToken cancellationToken, WorkflowActivityCatalog.Read? current = null)
    {
        // The envelope alone decides admission (kind, source, classification), so the policy is asked before any read.
        if (!await AdmittedAsync(session, WorkflowActivityCatalog.Attachment(new(WorkflowActivityCatalog.Status.Denied, [], null)), diagnostics, cancellationToken))
            return null;
        // A read this collection already made (to check property context) is the same answer; it is not read twice.
        var read = current ?? await WorkflowActivityCatalog.ReadAsync(catalogs, cancellationToken, logger);
        if (read.Status == WorkflowActivityCatalog.Status.Unavailable)
            diagnostics.Add(new(WorkflowDraftContextProvider.SourceId, WorkflowActivityCatalog.UnavailableDiagnostic, read.Reason!, false));
        return WorkflowActivityCatalog.Attachment(read);
    }

    /// <summary>
    /// Whether the session's host policy admits a server read of this envelope. Withholding one is not a failure: the
    /// context stays exactly what it was before the module produced server reads, and an optional diagnostic says so.
    /// </summary>
    private async Task<bool> AdmittedAsync(AssistantSession session, AssistantContextAttachment envelope, ICollection<AssistantContributionDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        // Asked as the engine will ask it: after its sanitizer has redacted secret context.
        var sanitized = envelope.Sensitivity == AssistantContextSensitivity.Secret ? envelope with { Sensitivity = AssistantContextSensitivity.SecretRedacted } : envelope;
        if ((await policies.EvaluateContextAsync(session.Policy, [sanitized], cancellationToken)).Allowed) return true;
        if (!diagnostics.Any(item => item.Code == WithheldDiagnostic && item.Message.Contains(envelope.ContentType, StringComparison.Ordinal)))
            diagnostics.Add(new(WorkflowDraftContextProvider.SourceId, WithheldDiagnostic,
                $"The host policy does not admit the {envelope.ContentType} context, so it was not contributed.", false));
        return false;
    }

    /// <summary>
    /// The actor's current permissions on one exact target, from the same decisions the engine uses to advertise the
    /// module's tools: host authority for each tool and the owning workflow definition authorizer. Read was already
    /// established by the disclosure check; manage is reported as allowed, denied or unavailable (the owner could not decide).
    /// </summary>
    public async Task<AssistantContextAttachment?> ReadPermissionsAsync(AssistantSession session, AssistantResourceTarget target,
        AssistantContextSensitivity sensitivity, ICollection<AssistantContributionDiagnostic> diagnostics, CancellationToken cancellationToken)
    {
        if (!await AdmittedAsync(session, Permissions(target, sensitivity, "permissions", null), diagnostics, cancellationToken)) return null;
        if (target.ResourceType == WorkflowAssistantSnapshot.TemplateResourceType)
            return await ReadTemplatePermissionsAsync(session, target, sensitivity, cancellationToken);
        var host = await authorizer.AuthorizeAsync(WorkflowSetDesignerPositionTool.Contract, session.ActorId, session.TenantId, target, cancellationToken);
        // The owner's manage decision is asked once and shared by every manage-gated tool; `manage` itself reports it only
        // through the layout tool's host decision, while each tool is advertised by its own host decision.
        var ownerDecision = await WorkflowResourceAuthority.AuthorizeAsync(resourceAuthorizers, session.ActorId, session.TenantId, target, true, cancellationToken);
        var owner = host.Allowed ? ownerDecision : null;
        var manage = owner is { Allowed: true } ? "allowed" : owner is not null && WorkflowResourceAuthority.IsUnavailable(owner) ? "unavailable" : "denied";
        // Tools are reported by the engine's own advertisement rule: each tool's own descriptor through the host authorizer,
        // its owner decision and the session's capability policy for its name. The read tool's owner decision is the read
        // this disclosure was just admitted on, for the same actor, tenant and target; the host check below repeats the
        // disclosure gate's own decision and keeps the rule local rather than relying on that gate.
        var tools = new List<string>();
        if ((await authorizer.AuthorizeAsync(WorkflowReadGraphTool.Contract, session.ActorId, session.TenantId, target, cancellationToken)).Allowed
            && (await policies.EvaluateCapabilityAsync(session.Policy, WorkflowReadGraphTool.ToolName, cancellationToken)).Allowed)
            tools.Add(WorkflowReadGraphTool.ToolName);
        if (manage == "allowed" && (await policies.EvaluateCapabilityAsync(session.Policy, WorkflowSetDesignerPositionTool.ToolName, cancellationToken)).Allowed)
            tools.Add(WorkflowSetDesignerPositionTool.ToolName);
        // The batch tool has its own descriptor, so the host decides it separately; the owner's manage answer is shared.
        if (ownerDecision is { Allowed: true } && (await authorizer.AuthorizeAsync(WorkflowApplyOperationBatchTool.Contract, session.ActorId, session.TenantId, target, cancellationToken)).Allowed
            && (await policies.EvaluateCapabilityAsync(session.Policy, WorkflowApplyOperationBatchTool.ToolName, cancellationToken)).Allowed)
            tools.Add(WorkflowApplyOperationBatchTool.ToolName);
        // Capabilities are reported by their own ids under the session's capability policy, as the Assistant API admits a
        // requested capability, independent of tool advertisement. Proposing a change is reported only with manage allowed,
        // which includes the host decision for the layout tool, so this is stricter than the API's admission.
        var capabilities = new List<string>();
        foreach (var capability in manage == "allowed" ? new[] { "workflow.explain", "workflow.propose-change" } : new[] { "workflow.explain" })
            if ((await policies.EvaluateCapabilityAsync(session.Policy, capability, cancellationToken)).Allowed) capabilities.Add(capability);
        var content = JsonSerializer.SerializeToElement(new
        {
            workflowDefinitionId = target.ResourceId, revision = target.Revision, read = "allowed", manage, capabilities, tools
        }, JsonOptions);
        var summary = manage switch
        {
            "allowed" => "The actor may read this workflow and propose reviewed changes to it.",
            "unavailable" => "The actor may read this workflow. Whether it may change it could not be decided, so changes cannot be proposed now.",
            _ => "The actor may read this workflow but not change it: explanation only."
        };
        return Permissions(target, sensitivity, summary, content);
    }

    /// <summary>
    /// A template's permissions: read was established by the disclosure check, and changing it is the host's design manage
    /// decision for the batch tool. No workflow definition authority is asked (FR-024).
    /// </summary>
    private async Task<AssistantContextAttachment> ReadTemplatePermissionsAsync(AssistantSession session, AssistantResourceTarget target, AssistantContextSensitivity sensitivity,
        CancellationToken cancellationToken)
    {
        var allowed = (await authorizer.AuthorizeAsync(WorkflowApplyOperationBatchTool.Contract, session.ActorId, session.TenantId, target, cancellationToken)).Allowed;
        var tools = new List<string>();
        if (allowed && (await policies.EvaluateCapabilityAsync(session.Policy, WorkflowApplyOperationBatchTool.ToolName, cancellationToken)).Allowed)
            tools.Add(WorkflowApplyOperationBatchTool.ToolName);
        var capabilities = new List<string>();
        foreach (var capability in allowed ? new[] { "workflow.explain", "workflow.propose-change" } : new[] { "workflow.explain" })
            if ((await policies.EvaluateCapabilityAsync(session.Policy, capability, cancellationToken)).Allowed) capabilities.Add(capability);
        var content = JsonSerializer.SerializeToElement(new
        {
            templateId = target.ResourceId, revision = target.Revision, read = "allowed", manage = allowed ? "allowed" : "denied", capabilities, tools
        }, JsonOptions);
        return Permissions(target, sensitivity, allowed ? "The actor may read this template and propose reviewed changes to its working state."
            : "The actor may read this template but not change it: explanation only.", content);
    }

    // The permissions name the target, so they are classified like the snapshot that named it.
    private static AssistantContextAttachment Permissions(AssistantResourceTarget target, AssistantContextSensitivity sensitivity, string summary, JsonElement? content) =>
        new($"workflow:permissions:{target.ResourceId}:{target.Revision}", "workflows.permissions", target.ResourceId, "Workflow permissions",
            PermissionsContentType, sensitivity, "permissions", summary, content,
            new Dictionary<string, string>
            {
                [target.ResourceType == WorkflowAssistantSnapshot.TemplateResourceType ? "templateId" : "workflowDefinitionId"] = target.ResourceId!,
                ["revision"] = target.Revision ?? string.Empty
            })
        {
            ModuleId = WorkflowAssistantSnapshot.ModuleId, SchemaVersion = "1", Target = target, Origin = AssistantContextOrigin.AuthoritativeRead, AssistantScopes = []
        };
}
