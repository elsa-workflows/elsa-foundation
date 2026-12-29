using Elsa.Api.Capabilities.Models;

namespace Elsa.Architecture.Tests;

/// <summary>The link names and routes that clients discover, stated apart from the internal declarations they check.</summary>
internal static class ExpectedApiCapabilities
{
    public static ApiCapabilityDeclaration ActivityDesign { get; } = new(
        "elsa.api.activity-design",
        1,
        [
            new("activity-catalog", "design/activities/catalog"),
            new("activity-authoring-capabilities", "design/activities/authoring-capabilities"),
            new("activity-definitions", "design/activities/definitions"),
            new("activity-definition", "design/activities/definitions/{definitionId}", true),
            new("activity-definition-restore", "design/activities/definitions/{definitionId}/restore", true),
            new("activity-definition-drafts", "design/activities/definitions/{definitionId}/drafts", true),
            new("activity-definition-draft", "design/activities/drafts/{draftId}", true),
            new("activity-draft-candidate-validation", "design/activities/drafts/{draftId}/candidate-validation", true),
            new("activity-version-candidate-validation", "design/activities/versions/{versionId}/candidate-validation", true),
            new("activity-draft-validation", "design/activities/drafts/{draftId}/validate", true),
            new("activity-draft-contract-proposals", "design/activities/drafts/{draftId}/contract-proposals", true),
            new("activity-draft-contract-proposals-apply", "design/activities/drafts/{draftId}/contract-proposals/apply", true),
            new("activity-definition-versions", "design/activities/definitions/{definitionId}/versions", true),
            new("activity-definition-version", "design/activities/versions/{versionId}", true),
            new("activity-version-export", "design/activities/versions/{versionId}/export", true),
            new("activity-version-diff", "design/activities/versions/{fromVersionId}/diff/{toVersionId}", true),
            new("activity-definition-fork-preview", "design/activities/definitions/{definitionId}/fork-previews", true),
            new("activity-definition-fork-apply", "design/activities/fork-candidates/{candidateId}/apply", true),
            new("activity-definition-fork-status", "design/activities/forks/{idempotencyKey}", true),
            new("activity-draft-conflict-copies", "design/activities/drafts/{draftId}/conflict-copies", true),
            new("activity-definition-recommendation", "design/activities/definitions/{definitionId}/recommendation", true),
            new("recommended-activity-definitions", "design/activities/definitions/picker"),
            new("activity-availability", "design/activities/availability/settings"),
            new("activity-availability-diagnostics", "design/activities/availability/diagnostics"),
            new("activity-version-dependencies", "design/activities/versions/{versionId}/dependencies", true),
            new("activity-upgrade-plans", "design/activities/upgrade-plans"),
            new("activity-upgrade-plan", "design/activities/upgrade-plans/{planId}", true),
            new("activity-upgrade-plan-apply", "design/activities/upgrade-plans/{planId}/apply", true),
            new("activity-upgrade-apply-receipt", "design/activities/upgrade-plans/{planId}/receipts/{receiptId}", true),
            new("activity-upgrade-plan-refresh", "design/activities/upgrade-plans/{planId}/refresh", true)
        ],
        "ActivitiesDesignApi");

    public static ApiCapabilityDeclaration WorkflowDesign { get; } = new(
        "elsa.api.workflow-design",
        1,
        [
            new("workflow-definitions", "design/workflows/definitions"),
            new("workflow-definition-submit-schema", "design/workflows/definitions/submit/schema"),
            new("activity-structures", "design/workflows/structures"),
            new("workflow-drafts", "design/workflows/drafts/{draftId}", true),
            new("workflow-draft-candidate-validation", "design/workflows/drafts/{draftId}/candidate-validation", true),
            new("workflow-draft-validations", "design/workflows/drafts/{draftId}/validations", true),
            new("workflow-draft-promote-version-preflight", "design/workflows/drafts/{draftId}/promotion-preflight", true),
            new("workflow-draft-promote-exact-version", "design/workflows/drafts/{draftId}/promote", true),
            new("workflow-versions", "design/workflows/versions/{versionId}", true),
            new("workflow-version-restore", "design/workflows/versions/{versionId}/restore", true)
        ],
        "WorkflowsDesignApi");

    public static ApiCapabilityDeclaration Publishing { get; } = new(
        "elsa.api.publishing",
        1,
        [
            new("incident-strategies", "publishing/incident-strategies"),
            new("publication-snapshot-preflight", "publishing/workflows/preflight"),
            new("publication-preflight", "publishing/workflows/{versionId}/preflight", true),
            new("activity-publication-preflight", "design/activities/drafts/{draftId}/publication-preflight", true),
            new("activity-publication", "design/activities/drafts/{draftId}/publish", true),
            new("activity-publication-receipt", "design/activities/publications/{idempotencyKey}", true),
            new("workflow-publish", "publishing/workflows/{versionId}/publish", true),
            new("publication-slot-unpublish", "publishing/workflows/{definitionId}/slots/{slotName}", true),
            new("publication-slot-unpublish-reviewed", "publishing/workflows/{definitionId}/slots/{slotName}/unpublish/{expectedRevision}", true),
            new("publication-slot-restore", "publishing/workflows/{definitionId}/slots/{slotName}/restore", true),
            new("publication-record", "publishing/publications/{publicationId}", true),
            new("workflow-executable-export", "publishing/workflows/{versionId}/executable-export", true),
            new("publication-policy", "publishing/workflows/{definitionId}/policy", true)
        ],
        "WorkflowsPublishingApi");
}
