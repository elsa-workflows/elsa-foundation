namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Reads the runs of a workflow that have not ended: they run, wait or need attention.</summary>
/// <remarks>Test runs are left out. They run a draft and end when their time is up.</remarks>
public interface IUnfinishedWorkflowRunReader
{
    IAsyncEnumerable<UnfinishedWorkflowRun> ListAsync(string definitionId, CancellationToken cancellationToken = default);
}

/// <param name="ArtifactId">The executable that the run runs.</param>
/// <param name="DefinitionVersionId">The version that was published when the run started. Null for a run that another workflow started.</param>
public sealed record UnfinishedWorkflowRun(string ArtifactId, string? DefinitionVersionId);
