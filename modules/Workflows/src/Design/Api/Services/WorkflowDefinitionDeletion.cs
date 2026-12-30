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
    /// Runs <paramref name="delete"/>, which commits the deletion, and then unpublishes. In this order a refused deletion takes
    /// nothing out of service, and a publish that is still running is either refused or undone.
    /// </summary>
    public async Task DeleteAsync(HttpContext http, IReadOnlyCollection<string> definitionIds, Func<Task> delete, CancellationToken cancellationToken)
    {
        if (unpublisher is null || definitionIds.Count == 0)
        {
            await delete();
            return;
        }

        var states = await publicationStates.ListByDefinitionIdsAsync(definitionIds, cancellationToken);
        if (states.Values.Any(summary => summary.State == WorkflowDefinitionPublicationState.Published) &&
            !await WorkflowLibraryAccess.AllowsAsync(http, WorkflowDesignPermissions.ManagePublishing, null, cancellationToken))
            throw new WorkflowLibraryAuthorizationException("Deleting a published workflow also unpublishes it, and you don't have permission to do that.");
        await unpublisher.EnsureCanUnpublishAsync(definitionIds, cancellationToken);

        await delete();
        // The deletion is committed: a caller that goes away must not leave the workflow in service.
        await unpublisher.UnpublishDeletedAsync(definitionIds, CancellationToken.None);
    }
}
