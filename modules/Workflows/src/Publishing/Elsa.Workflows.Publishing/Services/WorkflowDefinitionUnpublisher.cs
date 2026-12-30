using Elsa.Locking.Core;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Publishing.Services;

internal sealed class WorkflowDefinitionUnpublisher(
    IWorkflowActivationAuthority activationAuthority,
    IPublicationSlotUnpublisher slotUnpublisher,
    IDistributedLockProvider lockProvider,
    ILogger<WorkflowDefinitionUnpublisher> logger) : IWorkflowDefinitionUnpublisher
{
    public async Task EnsureCanUnpublishAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default)
    {
        var slots = await activationAuthority.ListByDefinitionIdsAsync(definitionIds, cancellationToken);
        if (slots.FirstOrDefault(slot => slot.ActiveActivationId is not null && slot.Source?.IsSameOwnerAs(PublicationActivator.Source) != true) is { } slot)
            throw new WorkflowDefinitionStillPublishedException(slot.WorkflowDefinitionId, [slot.SlotName],
                $"It is owned by activation source '{slot.Source?.Describe() ?? "unknown"}' and can only be withdrawn through that source.");
    }

    public async Task UnpublishDeletedAsync(IReadOnlyCollection<string> definitionIds, CancellationToken cancellationToken = default)
    {
        var failures = new Dictionary<string, Exception>(StringComparer.Ordinal);
        foreach (var definitionId in definitionIds)
        {
            try
            {
                foreach (var slot in await ListActiveSlotsAsync(definitionId, cancellationToken))
                    await UnpublishAsync(slot, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogError(exception, "Workflow definition {DefinitionId} is deleted, but unpublishing it failed, so its triggers can still start it", definitionId);
                failures.Add(definitionId, exception);
            }
        }

        if (failures.Count > 0)
            throw new DeletedWorkflowStillPublishedException(failures.Keys, failures.Values.First());
    }

    /// <summary>
    /// A publish checks under the definition's lock that the workflow isn't deleted. Taking that lock after the deletion waits
    /// for a publish that passed the check before; no later one passes it. So these are the last active slots.
    /// </summary>
    private Task<WorkflowActivationSlot[]> ListActiveSlotsAsync(string definitionId, CancellationToken cancellationToken) =>
        lockProvider.RunUnderLockAsync(
            WorkflowDesignPersistenceLockKeys.DefinitionKey(definitionId),
            async token => (await activationAuthority.ListByDefinitionAsync(definitionId, token)).Where(slot => slot.ActiveActivationId is not null).ToArray(),
            cancellationToken);

    private async Task UnpublishAsync(WorkflowActivationSlot slot, CancellationToken cancellationToken)
    {
        try
        {
            await slotUnpublisher.UnpublishAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The slot can be empty while a part outside the runtime's commit still has to confirm it. The runtime keeps
            // retrying that by itself, and the workflow is out of service.
            if (await activationAuthority.FindAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken) is { ActiveActivationId: not null })
                throw;
            logger.LogWarning(exception, "Slot {SlotName} of deleted workflow definition {DefinitionId} is unpublished, but not everything has confirmed it yet",
                slot.SlotName, slot.WorkflowDefinitionId);
        }
    }
}
