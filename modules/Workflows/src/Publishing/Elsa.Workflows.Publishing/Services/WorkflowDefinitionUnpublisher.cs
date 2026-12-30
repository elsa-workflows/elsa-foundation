using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Publishing.Exceptions;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa.Workflows.Publishing.Services;

internal sealed class WorkflowDefinitionUnpublisher(
    IWorkflowActivationAuthority activationAuthority,
    IPublicationSlotUnpublisher slotUnpublisher) : IWorkflowDefinitionUnpublisher
{
    public async Task UnpublishAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default)
    {
        var slots = await activationAuthority.ListByDefinitionIdsAsync(definitionIds, cancellationToken);
        foreach (var slot in slots.Where(slot => slot.ActiveActivationId is not null))
        {
            try
            {
                await slotUnpublisher.UnpublishAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken);
            }
            catch (Exception exception) when (exception is PublicationActivationException or PublicationSlotNotFoundException)
            {
                throw new WorkflowDefinitionStillPublishedException(slot.WorkflowDefinitionId, slot.SlotName, exception);
            }
        }
    }
}
