namespace Elsa.Workflows.Design.Persistence.Core.Models;

/// <summary>
/// Provider-neutral persistence projection containing the authored lifecycle facts required to
/// enrich a workflow-definition list without loading each definition's draft and versions separately.
/// </summary>
public sealed record WorkflowDefinitionListProjection(
    string WorkflowDefinitionId,
    string? DraftId,
    string? LatestVersionId,
    string? LatestVersion,
    int VersionCount,
    string? DraftSourceVersionId = null,
    string? DraftSourceVersion = null,
    IReadOnlyList<WorkflowDefinitionVersionProjection>? Versions = null);

/// <summary>One saved workflow-definition version, without its authored content.</summary>
/// <param name="EqualsDraft">Whether the current draft of the definition holds the same workflow. False without a draft.</param>
public sealed record WorkflowDefinitionVersionProjection(string Id, string Version, bool EqualsDraft);
