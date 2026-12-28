using Elsa.Api.AspNetCore;
using Elsa.Events.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Services;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Models;
using MinimalEndpoints;

namespace Elsa.Workflows.Design.Api.Endpoints.Drafts.PromotionPreflight;

[Post("drafts/{draftId}/promotion-preflight")]
[RequirePermission(WorkflowDesignPermissions.Manage)]
internal sealed class Endpoint(
    IWorkflowDefinitionDraftStore draftStore,
    IWorkflowDefinitionVersionStore versionStore,
    IWorkflowDefinitionVersionLayoutStore layoutStore,
    IInlineEventPublisher inlineEventPublisher) : ApiEndpoint<PreflightDraftPromotion, PromotionPreflightAssessmentView>
{
    public override void Configure(ApiEndpointOptions options)
    {
        options.Operation = "DraftsPromotionPreflight";
        options.Accepts = ["application/json"];
    }

    public override async Task<PromotionPreflightAssessmentView> HandleAsync(
        PreflightDraftPromotion request,
        CancellationToken cancellationToken)
    {
        var current = await draftStore.FindWithLayoutByIdAsync(request.DraftId, cancellationToken)
            ?? throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinitionDraft), request.DraftId);
        // Only errors block promotion; warnings do not (as promotion itself filters them), and Studio reads them from the
        // validations endpoint, so the preflight neither counts nor lists them (spec 261 FR-515).
        var errors = (await inlineEventPublisher.TryDeriveValidationErrorsAsync(current.Draft, cancellationToken))
            .Where(error => !string.Equals(error.Severity, ValidationSeverities.Warning, StringComparison.Ordinal))
            .ToArray();
        var assessment = await WorkflowPromotionAssessor.AssessAsync(current, request.RequestedVersion, versionStore, layoutStore, cancellationToken);
        var issues = errors
            .Select(error => new PromotionPreflightIssueView("draft-validation", error.Message, error.Path))
            .Concat(assessment.Issues.Select(issue => new PromotionPreflightIssueView(issue.Code, issue.Message)))
            .ToArray();
        return new PromotionPreflightAssessmentView(
            errors.Length == 0 && assessment.IsReady,
            assessment.AssignmentMode,
            assessment.RequestedVersion,
            assessment.ResolvedVersion,
            assessment.LatestVersion,
            assessment.ExistingVersionId,
            issues);
    }
}
