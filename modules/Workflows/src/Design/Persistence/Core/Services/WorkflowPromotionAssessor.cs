using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Stores;

namespace Elsa.Workflows.Design.Persistence.Core.Services;

/// <summary>
/// Decides which version a draft becomes. The preflight and the promotion itself both ask here, so what the preflight
/// announces is what the promotion does.
/// </summary>
public static class WorkflowPromotionAssessor
{
    /// <summary>
    /// A draft that equals the latest version is that version already, so without a requested version it gets no new one.
    /// A requested version is always a new one.
    /// </summary>
    public static async Task<WorkflowPromotionVersionAssessment> AssessAsync(
        DraftWithLayout draft,
        string? requestedVersion,
        IWorkflowDefinitionVersionStore versions,
        IWorkflowDefinitionVersionLayoutStore layouts,
        CancellationToken cancellationToken)
    {
        var definitionId = draft.Draft.WorkflowDefinitionId;
        var latest = await versions.FindLatestVersionAsync(definitionId, cancellationToken);
        if (requestedVersion is null && latest is not null &&
            draft.HasContentOf(latest, await layouts.FindByVersionIdAsync(latest.Id, cancellationToken)))
            return new(true, "automatic", null, latest.Version, latest.Version, []) { ExistingVersionId = latest.Id };

        var assessment = WorkflowVersionNumbering.AssessPromotion(latest?.Version, requestedVersion, versionIdentityExists: false);
        return WorkflowVersionNumbering.GetCandidateIdentitySortKey(assessment) is { } identity &&
               await versions.ExistsAsync(definitionId, identity, cancellationToken)
            ? WorkflowVersionNumbering.AssessPromotion(latest?.Version, requestedVersion, versionIdentityExists: true)
            : assessment;
    }

    /// <summary>Whether the draft holds the same workflow, layout and activity names and descriptions as a version.</summary>
    public static bool HasContentOf(this DraftWithLayout draft, WorkflowDefinitionVersion version, WorkflowDefinitionVersionLayout? layout) =>
        WorkflowDraftStateHash.Compute(draft.Draft.StateSource) == WorkflowDraftStateHash.Compute(version.StateSource) &&
        AreEqual(draft.Layout, layout?.Records) &&
        AreEqual(draft.ActivityPresentation, layout?.ActivityPresentation);

    // As JSON, because a layout record carries JSON that Studio wrote, and that has no equality of its own.
    private static bool AreEqual<T>(IEnumerable<T> left, IEnumerable<T>? right) =>
        JsonHashInput.Hash(left.ToArray()) == JsonHashInput.Hash((right ?? []).ToArray());
}
