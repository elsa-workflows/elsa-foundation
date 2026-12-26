namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>Thrown when a workflow version cannot be deleted yet. The message says what uses it and what to do first.</summary>
public sealed class WorkflowVersionInUseException(string versionId, string reason) : InvalidOperationException(reason)
{
    public string VersionId { get; } = versionId;
}
