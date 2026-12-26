namespace Elsa.Workflows.Design.Api.Models;

/// <summary>Authoritative for the observed state, but advisory and non-reserving for a later promotion.</summary>
/// <param name="ExistingVersionId">The version that the draft equals. A promotion returns it and saves nothing. Null when it makes a new version.</param>
internal sealed record PromotionPreflightAssessmentView(
    bool IsReady,
    string AssignmentMode,
    string? RequestedVersion,
    string? ResolvedVersion,
    string? LatestVersion,
    string? ExistingVersionId,
    IReadOnlyCollection<PromotionPreflightIssueView> Issues);

internal sealed record PromotionPreflightIssueView(string Code, string Message, string? Path = null);
