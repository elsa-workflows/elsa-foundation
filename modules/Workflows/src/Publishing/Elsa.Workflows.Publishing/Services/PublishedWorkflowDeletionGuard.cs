using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Refuses permanent deletion of a workflow definition while it is still live in the publishing vertical:
/// a publication slot that holds an active publication, or a live Published-scope executable source reference.
/// Hard-deleting the design rows in that state strands the runtime executable and its Published reference
/// against a definition that no longer exists, so the definition must be unpublished first. Both checks run
/// because the slot authority and the source reference can desync — either one alone keeps the runtime live.
/// It implements <see cref="IWorkflowDefinitionPublicationDeletionGuard"/> rather than the base veto contract
/// because its presence is what makes permanent deletion possible at all: a host without it cannot answer the
/// question and refuses.
/// </summary>
public sealed class PublishedWorkflowDeletionGuard(
    IWorkflowActivationAuthority activationAuthority,
    IWorkflowExecutableSourceReferenceReader sourceReferenceReader,
    TimeProvider timeProvider) : IWorkflowDefinitionPublicationDeletionGuard
{
    public async Task EnsureCanDeleteAsync(string definitionId, CancellationToken cancellationToken = default)
    {
        var slots = await activationAuthority.ListByDefinitionAsync(definitionId, cancellationToken);
        var activeSlotNames = slots
            .Where(slot => slot.ActiveActivationId is not null)
            .Select(slot => slot.SlotName)
            .ToArray();
        if (activeSlotNames.Length > 0)
            throw new WorkflowDefinitionStillPublishedException(definitionId, activeSlotNames);

        var liveReferences = await sourceReferenceReader.ListAllAsync(
            WorkflowExecutableReferenceScope.Published,
            liveOnly: true,
            now: timeProvider.GetUtcNow(),
            cancellationToken: cancellationToken);
        if (liveReferences.Any(reference => StringComparer.Ordinal.Equals(reference.DefinitionId, definitionId)))
            throw new WorkflowDefinitionStillPublishedException(definitionId, []);
    }
}
