using Elsa.Workflows.Design.Api.Authorization;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Models;
using Microsoft.AspNetCore.Http;

namespace Elsa.Workflows.Design.Api.Services;

/// <summary>Moves workflow definitions to the recycle bin and takes them out of service, so that no trigger starts a deleted workflow.</summary>
internal sealed class WorkflowDefinitionDeletion(
    IWorkflowDefinitionPublicationStateLookup publicationStates,
    IWorkflowDefinitionUnpublisher? unpublisher = null)
{
    /// <summary>
    /// Unpublishes the definitions before <paramref name="delete"/>: when that fails, nothing is deleted, and when the deletion
    /// fails, no deleted workflow is in service.
    /// </summary>
    public async Task DeleteAsync(HttpContext http, IReadOnlyCollection<string> definitionIds, Func<Task> delete, CancellationToken cancellationToken)
    {
        if (await PublishedAsync(definitionIds, cancellationToken) is { Length: > 0 } published)
        {
            if (!await WorkflowLibraryAccess.AllowsAsync(http, WorkflowDesignPermissions.ManagePublishing, null, cancellationToken))
                throw new WorkflowLibraryAuthorizationException("Deleting a published workflow also unpublishes it, and you don't have permission to do that.");
            await unpublisher!.UnpublishAsync(published, cancellationToken);
        }

        await delete();

        // A publish that was already running can have finished in between. A later one is refused, because the workflow is deleted.
        if (await PublishedAsync(definitionIds, CancellationToken.None) is { Length: > 0 } republished)
            await unpublisher!.UnpublishAsync(republished, CancellationToken.None);
    }

    private async Task<string[]> PublishedAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken) =>
        unpublisher is null
            ? []
            : (await publicationStates.ListByDefinitionIdsAsync(definitionIds, cancellationToken))
                .Where(entry => entry.Value.State == WorkflowDefinitionPublicationState.Published)
                .Select(entry => entry.Key)
                .ToArray();
}
