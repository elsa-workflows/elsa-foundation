using Elsa.Activities.Design.Core.Contracts;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Exceptions;
using Microsoft.Extensions.Logging;

namespace Elsa.AI.Workflows.Drafts;

/// <summary>
/// The workflow module's context source: the caller's working-state snapshot and request metadata, plus the server's own
/// reads of the activity design catalog (<c>workflow.catalog</c>) and the actor's permissions on the exact target
/// (<c>workflow.permissions</c>). The server reads are never accepted from a caller; they are read again for every turn.
/// </summary>
internal sealed class WorkflowDraftContextProvider(
    IAssistantSessionService sessions,
    IAssistantToolAuthorizer authorizer,
    IAssistantPolicyEvaluator policies,
    IEnumerable<IWorkflowDefinitionAuthorizer>? resourceAuthorizers = null,
    IEnumerable<IActivityAuthoringCatalog>? catalogs = null,
    ILogger<WorkflowDraftContextProvider>? logger = null) : IAssistantContextProvider
{
    internal const string SourceId = "workflows.context";
    internal const string PropertyContextUnverified = "assistant.workflow.property_context_unverified";
    private readonly WorkflowDraftServerReads _reads = new(authorizer, policies, resourceAuthorizers, catalogs, logger);

    public AssistantContextProviderDescriptor Descriptor { get; } = new(
        SourceId, WorkflowAssistantSnapshot.ModuleId, "workflow",
        ["workflow.definition", WorkflowRequestContext.ContentType, "workflow.guidance", WorkflowActivityCatalog.ContentType, WorkflowDraftServerReads.PermissionsContentType,
            WorkflowAssistantSnapshot.TemplateContentType],
        ["1"], ["workflow-definition", WorkflowAssistantSnapshot.TemplateResourceType]);

    public async ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default)
    {
        var attachments = new List<AssistantContextAttachment>();
        var diagnostics = new List<AssistantContributionDiagnostic>();
        // Each admitted target with its snapshot's classification, which the permissions read about it inherits.
        var targets = new List<(AssistantResourceTarget Target, AssistantContextSensitivity Sensitivity)>();
        var workflowContext = false;
        WorkflowActivityCatalog.Read? catalogRead = null;
        var session = await sessions.FindActiveAsync(request.SessionId, cancellationToken);
        if (session is null) return SessionDenied();
        foreach (var caller in request.CallerAttachments.Where(item =>
                     item.ModuleId == WorkflowAssistantSnapshot.ModuleId || item.ContentType?.StartsWith("workflow.", StringComparison.Ordinal) == true))
        {
            if (caller.ContentType == WorkflowRequestContext.ContentType && caller.SchemaVersion == "1")
            {
                if (WorkflowRequestContext.TryAdmit(caller, out var admitted))
                {
                    if (await RefuseDisclosureAsync(session, null, cancellationToken) is { } refused) diagnostics.Add(refused);
                    else
                    {
                        attachments.Add(admitted);
                        workflowContext = true;
                    }
                }
                else diagnostics.Add(new(SourceId, "assistant.workflow.request_invalid", "The workflow request must contain bounded request-kind and reference metadata.", true));
                continue;
            }
            // The catalog, permissions and guidance kinds are server-produced; a caller cannot supply them.
            if (caller.ContentType is not ("workflow.definition" or WorkflowAssistantSnapshot.TemplateContentType) || caller.SchemaVersion != "1")
            {
                diagnostics.Add(new(SourceId, "assistant.workflow.context_unsupported", "This workflow context kind or schema is not supported by the current module contribution.", true));
                continue;
            }
            if (!WorkflowAssistantSnapshot.TryRead(caller, out var snapshot, out var error))
            {
                diagnostics.Add(new(SourceId, "assistant.workflow.context_invalid", error, true));
                continue;
            }
            if (request.Client is not null && request.Client != snapshot!.Client || request.Target is { } requested && !WorkflowAssistantSnapshot.SameTarget(requested, snapshot!.Target))
            {
                diagnostics.Add(new(SourceId, "assistant.workflow.context_target_mismatch", "The workflow snapshot does not match the requested target and revision.", true));
                continue;
            }
            if (await RefuseDisclosureAsync(session, snapshot.Target, cancellationToken) is { } refusal)
            {
                diagnostics.Add(refusal);
                continue;
            }
            // The selected activity's property context is checked against the owning catalog's declared inputs, read once
            // per collection: an input the catalog does not declare, or a credential or sensitive input reported otherwise,
            // refuses the snapshot; when the catalog cannot confirm the activity, the property context is left out.
            if (snapshot.SelectedActivity is { } selected)
            {
                catalogRead ??= await WorkflowActivityCatalog.ReadAsync(catalogs, cancellationToken, logger);
                var verified = WorkflowActivityCatalog.Declares(catalogRead, selected, snapshot.Structure![selected.NodeId].Type);
                if (verified is false)
                {
                    diagnostics.Add(new(SourceId, "assistant.workflow.context_invalid",
                        "The selected activity's property context does not match the activity's declared inputs, so the snapshot was not admitted.", true));
                    continue;
                }
                if (verified is null)
                {
                    snapshot = snapshot.WithoutSelectedActivity();
                    diagnostics.Add(new(SourceId, PropertyContextUnverified,
                        "The activity design catalog could not confirm the selected activity's declared inputs, so its property context was left out.", false));
                }
            }
            var attachment = Describe(snapshot, caller.Sensitivity.AsAdmitted());
            attachments.Add(attachment);
            workflowContext = true;
            if (!targets.Any(item => item.Target == snapshot.Target)) targets.Add((snapshot.Target, attachment.Sensitivity));
        }
        if (request.CallerAttachments.Count == 0 && await RefuseDisclosureAsync(session, null, cancellationToken) is { } withheld)
            diagnostics.Add(withheld);
        // The server's own reads accompany admitted workflow context only: the catalog once, permissions per exact target.
        // A host policy that does not admit their kinds simply gets no server read, as before they existed.
        if (workflowContext && await _reads.ReadCatalogAsync(session, diagnostics, cancellationToken, catalogRead) is { } catalog) attachments.Add(catalog);
        foreach (var (target, sensitivity) in targets)
            if (await _reads.ReadPermissionsAsync(session, target, sensitivity, diagnostics, cancellationToken) is { } permissions) attachments.Add(permissions);
        attachments.Add(WorkflowDraftGuidance.Create());
        return new(attachments, diagnostics);
    }

    // A template editor's working state is its own resource: attributed to the template and its persisted revision.
    private static AssistantContextAttachment Describe(WorkflowAssistantSnapshot snapshot, AssistantContextSensitivity sensitivity)
    {
        var (id, revision, count) = (snapshot.Target.ResourceId!, snapshot.Target.Revision!, snapshot.Graph.Activities.Count);
        AssistantContextAttachment attachment = snapshot.IsTemplate
            ? new($"workflow-template:{id}:{revision}", "workflow.template", id, "Open template working state", WorkflowAssistantSnapshot.TemplateContentType, sensitivity, "selection",
                $"Reusable Workflow Template '{id}' (persisted revision '{snapshot.TemplateRevision}') at working revision '{revision}' contains {count} activity summaries.",
                snapshot.Content, new Dictionary<string, string> { ["templateId"] = id, ["templateRevision"] = snapshot.TemplateRevision!, ["revision"] = revision })
            : new($"workflow:{id}:{revision}", "workflow.definition", id, "Open workflow working state", "workflow.definition", sensitivity, "selection",
                $"Workflow '{id}' at revision '{revision}' contains {count} activity summaries.",
                snapshot.Content, new Dictionary<string, string> { ["workflowDefinitionId"] = id, ["revision"] = revision });
        return attachment with
        {
            ModuleId = WorkflowAssistantSnapshot.ModuleId, SchemaVersion = "1", Target = snapshot.Target,
            Origin = AssistantContextOrigin.ClientSnapshot, Client = snapshot.Client, AssistantScopes = ["/workflows"]
        };
    }

    public async ValueTask<AssistantContextContribution> AdmitDisclosureAsync(AssistantContextDisclosureRequest request, CancellationToken cancellationToken = default)
    {
        var session = await sessions.FindActiveAsync(request.SessionId, cancellationToken);
        if (session is null) return SessionDenied();
        // Each retained item keeps its position: an unchanged answer is then the identical projection (one disclosure
        // snapshot, never a reordered second one). Server reads and guidance are slots that are filled again below.
        var slots = new List<AssistantContextAttachment>();
        var targets = new List<AssistantResourceTarget?>();
        var catalog = new List<AssistantContextAttachment>();
        var permissions = new List<AssistantContextAttachment>();
        var guidance = false;
        foreach (var item in request.Context)
        {
            if (item.ModuleId != Descriptor.ModuleId || item.SchemaVersion != "1"
                || !Descriptor.ContextKinds.Contains(item.ContentType, StringComparer.Ordinal)) return ContextDenied();
            if (item.ContentType == "workflow.guidance" && item.Origin == AssistantContextOrigin.InstalledGuidance)
            {
                if (!guidance) slots.Add(item);
                guidance = true;
                continue;
            }
            if (item.Sensitivity == AssistantContextSensitivity.SecretRedacted)
            {
                targets.Add(null);
                slots.Add(item);
                continue;
            }
            // Server reads are retained only as this module produced them, never as caller material.
            if (item.ContentType == WorkflowActivityCatalog.ContentType)
            {
                if (item.Origin != AssistantContextOrigin.AuthoritativeRead || item.Target is not null) return ContextDenied();
                catalog.Add(item);
                slots.Add(item);
                continue;
            }
            if (item.ContentType == WorkflowDraftServerReads.PermissionsContentType)
            {
                if (item.Origin != AssistantContextOrigin.AuthoritativeRead
                    || !WorkflowAssistantSnapshot.IsEditorTarget(item.Target) || string.IsNullOrEmpty(item.Target!.ResourceId))
                    return ContextDenied();
                targets.Add(item.Target);
                permissions.Add(item);
                slots.Add(item);
                continue;
            }
            if (item.ContentType is "workflow.definition" or WorkflowAssistantSnapshot.TemplateContentType && WorkflowAssistantSnapshot.TryRead(item, out var snapshot, out _))
                targets.Add(snapshot.Target);
            else if (item.ContentType == WorkflowRequestContext.ContentType && WorkflowRequestContext.TryAdmit(item, out _))
                targets.Add(null);
            else return ContextDenied();
            slots.Add(item);
        }
        foreach (var result in request.Results)
        {
            if (result.Access is { } access && access.ModuleId != Descriptor.ModuleId) return ContextDenied();
            var target = result.Access?.Target ?? result.Receipt?.After;
            if (!WorkflowAssistantSnapshot.IsEditorTarget(target) || string.IsNullOrWhiteSpace(target!.ResourceId)) return ContextDenied();
            targets.Add(target);
        }
        if (targets.Count == 0) targets.Add(null);
        foreach (var target in targets.Distinct())
            if (await RefuseDisclosureAsync(session, target, cancellationToken) is { } refusal)
                return new([], [refusal]);

        // An editor revision belongs to its unsaved working state. A persisted revision read
        // cannot establish its freshness. Historical disclosure preserves the original binding;
        // receipt continuation withholds the obsolete snapshot without changing the receipt.
        if (request.IsReceiptContinuation)
            return new([WorkflowDraftGuidance.Create()], [new(SourceId, "assistant.workflow.context.receipt_only",
                "The prior working-state snapshot is withheld; the accepted outcome is historical evidence, not a fresh editor read.", false)]);
        var diagnostics = new List<AssistantContributionDiagnostic>();
        var replacements = new Dictionary<AssistantContextAttachment, AssistantContextAttachment?>(ReferenceEqualityComparer.Instance);
        if (request.IsHistorical)
        {
            // A disclosed catalog stays disclosable only while the actor may still read the catalog. The historical
            // projection is what was disclosed then; it is never presented as a fresh read.
            if (catalog.Any(WorkflowActivityCatalog.DisclosedEntries) && await RefuseCatalogAsync(cancellationToken) is { } catalogRefusal)
                return new([], [catalogRefusal]);
        }
        else
        {
            // The current turn never trusts a retained server read: each one is read again now, in its own position, so a
            // changed catalog or permission set is a new projection (and a new disclosure snapshot) and an unchanged one
            // is identical. A kind the host policy no longer admits is left out rather than failing the turn.
            var fresh = catalog.Count > 0 ? await _reads.ReadCatalogAsync(session, diagnostics, cancellationToken) : null;
            foreach (var item in catalog) replacements[item] = ReferenceEquals(item, catalog[0]) ? fresh : null;
            foreach (var group in permissions.GroupBy(item => item.Target))
            {
                var first = group.First();
                var current = await _reads.ReadPermissionsAsync(session, first.Target!, first.Sensitivity, diagnostics, cancellationToken);
                foreach (var item in group) replacements[item] = ReferenceEquals(item, first) ? current : null;
            }
        }
        var projection = new List<AssistantContextAttachment>();
        foreach (var slot in slots)
        {
            if (slot.ContentType == "workflow.guidance") projection.Add(WorkflowDraftGuidance.Create());
            else if (!replacements.TryGetValue(slot, out var replacement)) projection.Add(slot);
            else if (replacement is not null) projection.Add(replacement);
        }
        if (!guidance) projection.Add(WorkflowDraftGuidance.Create());
        return new(projection, diagnostics);
    }

    /// <summary>Null when the actor may still read the catalog; otherwise the required refusal, unavailable distinct from denied.</summary>
    private async Task<AssistantContributionDiagnostic?> RefuseCatalogAsync(CancellationToken cancellationToken) =>
        (await WorkflowActivityCatalog.CanReadAsync(catalogs, cancellationToken, logger)) switch
        {
            true => null,
            false => new(SourceId, "assistant.workflow.permission_denied", "Current read permission for the activity design catalog is required.", true),
            null => new(SourceId, ActivityAuthoringCatalogUnavailableException.UnavailableCode, ActivityAuthoringCatalogUnavailableException.FixedMessage, true)
                { OwnerUnavailable = true }
        };

    /// <summary>Null when the context may be disclosed; otherwise the required diagnostic that withholds it.</summary>
    private async Task<AssistantContributionDiagnostic?> RefuseDisclosureAsync(AssistantSession session, AssistantResourceTarget? target, CancellationToken cancellationToken)
    {
        if (!(await authorizer.AuthorizeAsync(WorkflowReadGraphTool.Contract, session.ActorId, session.TenantId, target, cancellationToken)).Allowed) return PermissionDenied();
        // Supplemental caller request metadata and public installed guidance do not claim a live
        // resource. Concrete snapshots/results require the owner domain's current read decision.
        // A template is its own resource: the host's design read decision above is its owner decision (FR-024).
        if (target is null || target.ResourceType == WorkflowAssistantSnapshot.TemplateResourceType) return null;
        var owner = await WorkflowResourceAuthority.AuthorizeAsync(resourceAuthorizers,
            session.ActorId, session.TenantId, target, false, cancellationToken);
        // An owner that cannot decide withholds the context too, reported as unavailable rather than denied.
        return owner.Allowed ? null : WorkflowResourceAuthority.IsUnavailable(owner) ? AuthorizationUnavailable() : PermissionDenied();
    }

    private AssistantContextContribution SessionDenied() => new([], [new(SourceId, "assistant.workflow.session_denied",
        "A current workflow session with an authenticated actor and tenant is required.", true)]);
    private AssistantContributionDiagnostic PermissionDenied() => new(SourceId, "assistant.workflow.permission_denied",
        "Current read permission for the workflow context is required.", true);
    // Marked as the owner being unavailable, so a collection refused only by this reports the same stable code as the
    // Design API (503). Only this diagnostic carries the marker; a denial stays the ordinary incomplete-context refusal.
    private AssistantContributionDiagnostic AuthorizationUnavailable() => new(SourceId, WorkflowDefinitionAuthorizationException.UnavailableCode,
        WorkflowResourceAuthority.UnavailableMessage, true) { OwnerUnavailable = true };
    private AssistantContextContribution ContextDenied() => new([], [new(SourceId, "assistant.workflow.disclosure_invalid",
        "The retained workflow evidence does not match this module's supported context and resource identities.", true)]);
}
