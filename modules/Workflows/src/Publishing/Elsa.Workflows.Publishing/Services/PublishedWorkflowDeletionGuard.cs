using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Refuses permanent deletion of a workflow definition while a publication slot still serves it. Deleting the design rows
/// then strands the runtime executable against a definition that no longer exists, so it must be unpublished first. The slot
/// says so from the publish's commit on (<see cref="IWorkflowActivationSwitch"/>), and the
/// definition's lock, which the deletion holds, keeps a publish out until the deletion is done.
/// It implements <see cref="IWorkflowDefinitionPublicationDeletionGuard"/> rather than the base veto contract
/// because its presence is what makes permanent deletion possible at all: a host without it cannot answer the
/// question and refuses.
/// </summary>
internal sealed class PublishedWorkflowDeletionGuard(IWorkflowActivationAuthority activationAuthority) : IWorkflowDefinitionPublicationDeletionGuard
{
    public async Task EnsureCanDeleteAsync(string definitionId, CancellationToken cancellationToken = default)
    {
        var slots = await activationAuthority.ListByDefinitionAsync(definitionId, cancellationToken);
        var activeSlotNames = slots
            .Where(slot => slot.ActiveActivationId is not null)
            .Select(slot => slot.SlotName)
            .ToArray();
        if (activeSlotNames.Length > 0)
            throw new WorkflowDefinitionStillPublishedException(definitionId, activeSlotNames, "Unpublish it first, then delete it permanently.");
    }
}
