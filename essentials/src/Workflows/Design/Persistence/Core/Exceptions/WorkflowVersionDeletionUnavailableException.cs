namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>Thrown when this host cannot tell whether a workflow version is still used, and so does not delete it.</summary>
public sealed class WorkflowVersionDeletionUnavailableException(string versionId)
    : InvalidOperationException(
        $"This host cannot delete workflow version '{versionId}', because it does not have both the publishing and the runtime " +
        "feature. Without them it cannot tell whether the version is still used. Delete it from a host that has both.")
{
    public string VersionId { get; } = versionId;
}
