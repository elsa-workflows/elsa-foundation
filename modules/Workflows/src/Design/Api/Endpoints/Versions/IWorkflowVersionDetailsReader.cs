using Elsa.Workflows.Design.Api.Models;
using Elsa.Workflows.Design.Api.Projections;
using Elsa.Workflows.Design.Persistence.Core.Stores;

namespace Elsa.Workflows.Design.Api.Endpoints.Versions;

/// <summary>
/// Composes the details view for one persisted workflow definition version: the version with its
/// definition and its stored layout.
/// </summary>
/// <remarks>
/// Shared by the version read path and the promote mutation, which returns the details of
/// the version that holds the draft.
/// </remarks>
internal interface IWorkflowVersionDetailsReader
{
    Task<WorkflowDefinitionVersionDetailsView> ReadAsync(string versionId, CancellationToken cancellationToken);
}

internal sealed class WorkflowVersionDetailsReader(
    IWorkflowDefinitionVersionStore versionStore,
    IWorkflowDefinitionVersionLayoutStore layoutStore) : IWorkflowVersionDetailsReader
{
    public async Task<WorkflowDefinitionVersionDetailsView> ReadAsync(string versionId, CancellationToken cancellationToken)
    {
        var version = await versionStore.GetWithDefinitionAsync(versionId, cancellationToken);
        var layout = await layoutStore.FindByVersionIdAsync(versionId, cancellationToken);
        return version.ToDetailsView(layout?.Records, layout?.ActivityPresentation);
    }
}
