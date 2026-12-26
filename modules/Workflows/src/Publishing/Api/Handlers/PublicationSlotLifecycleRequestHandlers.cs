using Elsa.Locking.Core;
using Elsa.Mediator.Core.Contracts;
using Elsa.Primitives.Exceptions;
using Elsa.Primitives.Identity;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Publishing.Api.Requests;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Exceptions;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Publishing.Api.Handlers;

/// <summary>Retracts a publication through the runtime-owned activation lifecycle.</summary>
public interface IPublicationSlotUnpublisher
{
    Task<WorkflowActivationSlot> UnpublishAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken);
    Task<WorkflowActivationSlot> UnpublishAtRevisionAsync(string workflowDefinitionId, string slotName, long expectedRevision, CancellationToken cancellationToken);
}

/// <summary>Reactivates a retired publication through the runtime-owned activation lifecycle.</summary>
public interface IPublicationSlotRestorer
{
    Task<WorkflowActivationSlot> RestoreAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken);
}

/// <summary>
/// Publishing bookkeeping around one runtime coordinator deactivation. Slot authority, projection removal,
/// observer notification and compensation belong exclusively to <see cref="IWorkflowActivationCoordinator"/>. The compensation
/// serves the publication again, so the definition must not be deleted meanwhile: hence its lock.
/// </summary>
public sealed class UnpublishPublicationSlotRequestHandler(
    IWorkflowActivationAuthority activationAuthority,
    IWorkflowActivationCoordinator activationCoordinator,
    IPublicationRecordStore publicationStore,
    IWorkflowExecutableStore executableStore,
    IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
    IDistributedLockProvider lockProvider,
    TimeProvider timeProvider,
    ILogger<UnpublishPublicationSlotRequestHandler>? logger = null) : IPublicationSlotUnpublisher, IRequestHandler<UnpublishPublicationSlot, WorkflowActivationSlot>
{
    public Task<WorkflowActivationSlot> UnpublishAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken) =>
        Handle(new UnpublishPublicationSlot(workflowDefinitionId, slotName), cancellationToken);

    public Task<WorkflowActivationSlot> UnpublishAtRevisionAsync(string workflowDefinitionId, string slotName, long expectedRevision, CancellationToken cancellationToken) =>
        UnpublishUnderLockAsync(workflowDefinitionId, slotName, expectedRevision, cancellationToken);

    public Task<WorkflowActivationSlot> Handle(UnpublishPublicationSlot request, CancellationToken cancellationToken) =>
        UnpublishUnderLockAsync(request.WorkflowDefinitionId, request.SlotName, expectedRevision: null, cancellationToken);

    private Task<WorkflowActivationSlot> UnpublishUnderLockAsync(string workflowDefinitionId, string slotName, long? expectedRevision, CancellationToken cancellationToken) =>
        lockProvider.RunUnderLockAsync(
            WorkflowDesignPersistenceLockKeys.DefinitionKey(workflowDefinitionId),
            token => UnpublishAsync(workflowDefinitionId, slotName, expectedRevision, token),
            cancellationToken);

    private async Task<WorkflowActivationSlot> UnpublishAsync(string workflowDefinitionId, string slotName, long? expectedRevision, CancellationToken cancellationToken)
    {
        var slot = await activationAuthority.FindAsync(workflowDefinitionId, slotName, cancellationToken)
            ?? throw new PublicationSlotNotFoundException($"Publication slot '{slotName}' does not exist.");
        if (expectedRevision is { } reviewedRevision && slot.Revision != reviewedRevision)
            throw SlotChanged();
        if (slot.ActiveActivationId is not { } publicationId)
        {
            if (activationCoordinator.RequiresInactiveAcknowledgment)
            {
                var completion = await activationCoordinator.EnsureServingAsync(workflowDefinitionId, slotName, cancellationToken);
                if (completion.Slot.SlotId != slot.SlotId || completion.Slot.Revision != slot.Revision ||
                    completion.Slot.ActiveActivationId is not null)
                    throw SlotChanged();
                if (!completion.Succeeded)
                    throw new PublicationActivationException(new(PublicationFailureCodes.ProjectionActivationFailed,
                        completion.Diagnostic ?? "The external publication withdrawal has not been confirmed."));
            }

            // An unpublish whose answer was lost after its switch left the journal behind.
            if (slot.UnpublishedActivationId is { } unpublishedId && await publicationStore.FindAsync(unpublishedId, cancellationToken) is { } unpublished)
                await PublicationRecordRetirement.RetireUnpublishedAsync(publicationStore, sourceReferenceStore, unpublished, timeProvider.GetUtcNow(), cancellationToken);
            return slot;
        }

        // Publishing can retract only a slot it owns. An activation inserted by another runtime source may have no
        // PublicationRecord at all; that is an ownership refusal, not missing publishing data.
        var publication = IsOwnedByPublishing(slot)
            ? await publicationStore.FindAsync(publicationId, cancellationToken)
            : null;
        if (publication is null)
            throw new PublicationActivationException(ForeignActivationFailure(slot, publicationId));

        var material = await PublicationSlotMaterialReader.FindAsync(executableStore, publication.ArtifactId, cancellationToken);
        var executable = material is not null ? material.NativeWorkflow
            : await executableStore.FindAsync(publication.ArtifactId, cancellationToken);
        if (material is null && executable is null)
            throw new PublicationSlotNotFoundException($"Executable artifact '{publication.ArtifactId}' is unavailable, so publication '{publicationId}' cannot be unpublished.");
        var sourceReference = publication.SourceReferenceId is { } referenceId
            ? await sourceReferenceStore.FindAsync(referenceId, cancellationToken) : null;
        // Native material can have a distinct logical definition, and its protected reference must keep the
        // material lifecycle even when producer and logical identities happen to match. Preserve legacy native
        // activation for existing unprotected publications and native-only coordinator replacements.
        var usesMaterialLifecycle = material?.Model is not null ||
            (material?.Identity.DefinitionId ?? executable!.Identity.DefinitionId) != slot.WorkflowDefinitionId || sourceReference?.PublicationScope is not null;
        if (usesMaterialLifecycle && material is null)
            throw new NotSupportedException("The selected artifact provider cannot read exact material for this logical publication lifecycle.");
        if (usesMaterialLifecycle && (publication.WorkflowDefinitionId != slot.WorkflowDefinitionId ||
            publication.SlotId != slot.SlotId || publication.SlotName != slot.SlotName ||
            publication.SourceReferenceId != WorkflowActivationReferenceIdentity.Create(publicationId)))
            throw new PublicationSlotNotFoundException("The material publication does not belong to the selected logical slot and source.");
        var deactivation = usesMaterialLifecycle
            ? await activationCoordinator.DeactivateMaterialAsync(new(slot.WorkflowDefinitionId, material!, slotName,
                PublicationActivator.Source, slot.Revision), cancellationToken)
            : await activationCoordinator.DeactivateAsync(new WorkflowDeactivationCommand(executable!, slotName,
                PublicationActivator.Source, slot.Revision), cancellationToken);
        var awaitingAcknowledgment = deactivation.Outcome == WorkflowActivationOutcome.CommittedPending;
        if (!deactivation.Succeeded && !awaitingAcknowledgment)
        {
            if (deactivation.Outcome == WorkflowActivationOutcome.Conflict)
                throw new PublicationActivationException(ToFailure(deactivation.Conflict, deactivation.Diagnostic));

            throw new InvalidOperationException(deactivation.CompensationDiagnostic is null
                ? $"Publication '{publicationId}' could not be unpublished; its slot authority and serving projections were restored. {deactivation.Diagnostic}"
                : $"Publication '{publicationId}' could not be unpublished and compensation failed: {deactivation.Diagnostic}");
        }

        var now = timeProvider.GetUtcNow();
        logger?.LogInformation(
            "Publication {PublicationId} of workflow definition {DefinitionId} was unpublished from slot {SlotName}",
            publicationId,
            publication.WorkflowDefinitionId,
            slotName);
        await PublicationRecordRetirement.RetireUnpublishedAsync(publicationStore, sourceReferenceStore, publication, now, cancellationToken);

        if (awaitingAcknowledgment)
            throw new PublicationActivationException(new(PublicationFailureCodes.ProjectionActivationFailed, deactivation.Diagnostic!));
        return deactivation.Slot;

        PublicationActivationException SlotChanged() => new(new PublicationFailure(
            PublicationFailureCodes.SlotRevisionConflict,
            $"Publication slot '{slotName}' changed after it was reviewed. Review the current slot before unpublishing it."));
    }

    private static bool IsOwnedByPublishing(WorkflowActivationSlot slot) =>
        slot.Source is { } source && source.IsSameOwnerAs(PublicationActivator.Source);

    private static PublicationFailure ForeignActivationFailure(WorkflowActivationSlot slot, string activationId) => new(
        PublicationFailureCodes.SlotOwnerConflict,
        $"Activation '{activationId}' of definition '{slot.WorkflowDefinitionId}' slot '{slot.SlotName}' was not published by " +
        $"'{PublicationActivator.Source.Describe()}'; it is owned by activation source '{slot.Source?.Describe() ?? "unknown"}' " +
        "and can only be withdrawn through that source.");

    internal static PublicationFailure ToFailure(WorkflowActivationConflict conflict, string? diagnostic) => conflict switch
    {
        WorkflowActivationConflict.ForeignSource =>
            new(PublicationFailureCodes.SlotOwnerConflict, diagnostic ?? "The activation slot is owned by another activation source."),
        _ => new(PublicationFailureCodes.SlotRevisionConflict, diagnostic ?? "The publication slot revision changed.")
    };
}

/// <summary>Restores the publication that was unpublished last through one runtime activation call.</summary>
public sealed class RestorePublicationSlotRequestHandler(
    IWorkflowActivationAuthority activationAuthority,
    IPublicationRecordStore publicationStore,
    IPublicationActivator activator,
    IWorkflowExecutableStore executableStore,
    IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
    IWorkflowDefinitionVersionStore versionStore,
    IDistributedLockProvider lockProvider,
    TimeProvider timeProvider,
    ILogger<RestorePublicationSlotRequestHandler>? logger = null) : IPublicationSlotRestorer, IRequestHandler<RestorePublicationSlot, WorkflowActivationSlot>
{
    public Task<WorkflowActivationSlot> RestoreAsync(string workflowDefinitionId, string slotName, CancellationToken cancellationToken) =>
        Handle(new RestorePublicationSlot(workflowDefinitionId, slotName), cancellationToken);

    public Task<WorkflowActivationSlot> Handle(RestorePublicationSlot request, CancellationToken cancellationToken) =>
        lockProvider.RunUnderLockAsync(
            WorkflowDesignPersistenceLockKeys.DefinitionKey(request.WorkflowDefinitionId),
            token => RestoreAsync(request, token),
            cancellationToken);

    private async Task<WorkflowActivationSlot> RestoreAsync(RestorePublicationSlot request, CancellationToken cancellationToken)
    {
        var slot = await activationAuthority.FindAsync(request.WorkflowDefinitionId, request.SlotName, cancellationToken)
            ?? throw new PublicationSlotNotFoundException($"Publication slot '{request.SlotName}' does not exist.");
        if (slot.ActiveActivationId is not null)
            return slot;

        // The slot knows what was unpublished last, also when the journal does not (yet). Only that version's executable is
        // sure to be stored still.
        var prior = slot.UnpublishedActivationId is { } unpublishedId ? await publicationStore.FindAsync(unpublishedId, cancellationToken) : null;
        if (prior is null)
            throw new PublicationSlotNotFoundException($"Publication slot '{request.SlotName}' has no unpublished publication to restore.");
        if (prior.WorkflowDefinitionId != slot.WorkflowDefinitionId || prior.SlotId != slot.SlotId || prior.SlotName != slot.SlotName)
            throw new PublicationSlotNotFoundException("The retired publication does not belong to the selected logical slot.");
        if (await versionStore.FindByIdAsync(prior.WorkflowDefinitionVersionId, cancellationToken) is null)
            throw EntityNotFoundException.ForEntity(typeof(WorkflowDefinitionVersion), prior.WorkflowDefinitionVersionId);
        var material = await PublicationSlotMaterialReader.FindAsync(executableStore, prior.ArtifactId, cancellationToken);
        var executable = material is not null ? material.NativeWorkflow
            : await executableStore.FindAsync(prior.ArtifactId, cancellationToken);
        if (material is null && executable is null)
            throw new PublicationSlotNotFoundException($"Executable artifact '{prior.ArtifactId}' is unavailable for restore.");

        var priorReference = prior.SourceReferenceId is { } priorReferenceId
            ? await sourceReferenceStore.FindAsync(priorReferenceId, cancellationToken)
            : null;
        var usesMaterialLifecycle = material?.Model is not null ||
            (material?.Identity.DefinitionId ?? executable!.Identity.DefinitionId) != slot.WorkflowDefinitionId || priorReference?.PublicationScope is not null;
        if (usesMaterialLifecycle && material is null)
            throw new NotSupportedException("The selected artifact provider cannot read exact material for this logical publication lifecycle.");
        if (usesMaterialLifecycle && (priorReference is null || priorReference.ArtifactId != material!.Identity.ArtifactId ||
            priorReference.DefinitionId != prior.WorkflowDefinitionId || priorReference.DefinitionVersionId != prior.WorkflowDefinitionVersionId ||
            priorReference.Scope != WorkflowExecutableReferenceScope.Published || priorReference.ActivationId != prior.PublicationId ||
            priorReference.SlotId != slot.SlotId || priorReference.SourceReferenceId != WorkflowActivationReferenceIdentity.Create(prior.PublicationId)))
            throw new PublicationSlotNotFoundException("The retired material publication lacks its exact logical source provenance.");
        var now = timeProvider.GetUtcNow();
        var publicationId = $"publication-{ShortIdentityGenerator.Generate(now)}";
        var sourceReferenceId = WorkflowActivationReferenceIdentity.Create(publicationId);
        var candidate = prior with
        {
            PublicationId = publicationId,
            SourceReferenceId = sourceReferenceId,
            ExpectedSlotRevision = slot.Revision,
            Status = PublicationStatus.Candidate,
            CreatedAt = now,
            ActivatedAt = null,
            RetiredAt = null,
            Failure = null
        };
        var reference = priorReference is null
            ? throw new PublicationSlotNotFoundException($"Publication '{prior.PublicationId}' has no source reference to restore.")
            : priorReference with
            {
                SourceReferenceId = sourceReferenceId,
                CreatedAt = now,
                PublishedAt = now,
                DeletedAt = null,
                DeletedReason = null,
                ActivationId = publicationId,
                SlotId = slot.SlotId
            };

        var activation = usesMaterialLifecycle
            ? await activator.ActivateMaterialAsync(new(candidate, material!, reference), cancellationToken)
            : await activator.ActivateAsync(new PublicationActivationRequest(candidate, executable!, reference), cancellationToken);
        if (!activation.Succeeded)
        {
            logger?.LogWarning(
                "Restore: activation of publication {PublicationId} for workflow definition {DefinitionId} failed with '{FailureCode}'",
                publicationId,
                candidate.WorkflowDefinitionId,
                activation.Failure?.Code);
            throw new PublicationActivationException(activation.Failure);
        }

        return activation.Slot;
    }
}

// SupportsModelMaterial qualifies model support, not the independent exact native-material read seam.
internal static class PublicationSlotMaterialReader
{
    internal static async ValueTask<RuntimeExecutionMaterial?> FindAsync(IWorkflowExecutableStore store, string artifactId, CancellationToken cancellationToken)
    {
        try { return await store.FindMaterialAsync(artifactId, cancellationToken); }
        catch (NotSupportedException) when (!store.SupportsModelMaterial)
        {
            // Genuine legacy native stores retain their ordinary path. Callers still refuse any protected or
            // distinct-logical publication before side effects when the exact material seam is unavailable.
            return null;
        }
    }
}
