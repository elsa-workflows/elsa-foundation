using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>Resolves publication intent deterministically using request, workflow, then host precedence.</summary>
internal sealed class PublicationPolicyResolver : IPublicationPolicyResolver
{
    public ResolvedPublicationAction Resolve(
        string workflowDefinitionId,
        string workflowDefinitionVersionId,
        PublicationRequestIntent? request,
        PublicationPolicy? workflowPolicy,
        PublicationPolicy hostPolicy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowDefinitionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowDefinitionVersionId);
        ArgumentNullException.ThrowIfNull(hostPolicy);

        if (workflowPolicy?.WorkflowDefinitionId is { } policyDefinitionId &&
            !StringComparer.Ordinal.Equals(policyDefinitionId, workflowDefinitionId))
            throw new PublicationPolicyResolutionException(PublicationFailureCodes.WorkflowPolicyMismatch, "The workflow publication policy belongs to another workflow definition.");

        if (hostPolicy.WorkflowDefinitionId is not null)
            throw new PublicationPolicyResolutionException(PublicationFailureCodes.InvalidHostPolicy, "The host publication policy cannot be scoped to a workflow definition.");

        if (request is not null)
            return ResolveRequest(workflowDefinitionId, workflowDefinitionVersionId, request, workflowPolicy ?? hostPolicy);

        var selectedPolicy = workflowPolicy ?? hostPolicy;
        if (selectedPolicy.DefaultAction == PublicationPolicyDefaultAction.RequireExplicitSlot)
            throw new PublicationPolicyResolutionException(PublicationFailureCodes.ExplicitSlotRequired, "This workflow requires an explicit publication slot.");

        var slotName = RequireSlotName(selectedPolicy.DefaultSlotName, PublicationFailureCodes.InvalidDefaultSlot);
        return new ResolvedPublicationAction(
            workflowDefinitionId,
            workflowDefinitionVersionId,
            PublicationAction.Replace,
            slotName,
            workflowPolicy is null ? PublicationPolicySource.Host : PublicationPolicySource.Workflow,
            selectedPolicy.Revision);
    }

    private static ResolvedPublicationAction ResolveRequest(
        string workflowDefinitionId,
        string workflowDefinitionVersionId,
        PublicationRequestIntent request,
        PublicationPolicy fallbackPolicy)
    {
        var slotName = request.Action switch
        {
            PublicationAction.PublishSideBySide => RequireNamedSideBySideSlot(request.SlotName),
            PublicationAction.Replace => string.IsNullOrWhiteSpace(request.SlotName)
                ? RequireSlotName(fallbackPolicy.DefaultSlotName, PublicationFailureCodes.InvalidDefaultSlot)
                : request.SlotName.Trim(),
            _ => throw new PublicationPolicyResolutionException(PublicationFailureCodes.UnsupportedAction, $"Publication action '{request.Action}' is not supported.")
        };

        return new ResolvedPublicationAction(
            workflowDefinitionId,
            workflowDefinitionVersionId,
            request.Action,
            slotName,
            PublicationPolicySource.Request,
            PolicyRevision: null);
    }

    private static string RequireNamedSideBySideSlot(string? slotName)
    {
        var normalized = RequireSlotName(slotName, PublicationFailureCodes.NamedSlotRequired);
        if (StringComparer.Ordinal.Equals(normalized, "default"))
            throw new PublicationPolicyResolutionException(PublicationFailureCodes.NamedSlotRequired, "Side-by-side publication requires a meaningful named slot other than 'default'.");
        return normalized;
    }

    private static string RequireSlotName(string? slotName, string code)
    {
        if (string.IsNullOrWhiteSpace(slotName))
            throw new PublicationPolicyResolutionException(code, "A publication slot name is required.");
        return slotName.Trim();
    }
}
