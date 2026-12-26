namespace Elsa.Workflows.Design.Api.Endpoints.Versions.Restore;

/// <param name="ReplaceDraftChanges">Confirms that changes in the draft that are not saved as a version may be lost.</param>
internal sealed record RestoreVersion(string? OperationKey, string VersionId, bool ReplaceDraftChanges = false);
