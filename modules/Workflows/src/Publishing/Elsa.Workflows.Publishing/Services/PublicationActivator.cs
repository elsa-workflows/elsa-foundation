using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.Executables;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Publishing's <see cref="PublicationRecord"/> bookkeeping wrapped around one call to the shared
/// <see cref="IWorkflowActivationCoordinator"/>.
/// </summary>
/// <remarks>
/// <para>
/// Leases, source references, serving projections, slot CAS, observer notification and compensation all belong to
/// the runtime coordinator. This type owns only the publication journal and maps runtime outcomes to publishing's
/// failure vocabulary.
/// </para>
/// <para>
/// The journal follows the slot; it never decides serving. It is written after the runtime's commit
/// (<see cref="IWorkflowActivationSwitch"/>), so a process that stops in between leaves it lagging the slot (#2223), and
/// <see cref="CompleteAsync"/> brings it back into line: before every activation, on a same-version republish that finds
/// the journal lagging, and at shell start. It reads the slot
/// and the source references, which the runtime owns, and writes only publication records.
/// </para>
/// </remarks>
public sealed class PublicationActivator(
    IWorkflowActivationCoordinator activationCoordinator,
    IPublicationRecordStore publicationStore,
    IWorkflowActivationAuthority activationAuthority,
    IWorkflowExecutableSourceReferenceStore sourceReferenceStore,
    TimeProvider timeProvider,
    ILogger<PublicationActivator>? logger = null) : IPublicationActivator
{
    /// <summary>The activation source every publish-pipeline request is owned by.</summary>
    public static WorkflowActivationSource Source => WorkflowActivationSource.Publishing;

    public async ValueTask<PublicationActivationResult> ActivateAsync(
        PublicationActivationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Candidate);
        ArgumentNullException.ThrowIfNull(request.Executable);
        ArgumentNullException.ThrowIfNull(request.Reference);
        return await ActivateCoreAsync(request.Candidate, token => activationCoordinator.ActivateAsync(
            new WorkflowActivationCommand(request.Executable, request.Reference, request.Candidate.SlotName,
                request.Candidate.PublicationId, Source, request.Candidate.ExpectedSlotRevision), token),
            materialRequest: false, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<PublicationActivationResult> ActivateMaterialAsync(
        PublicationMaterialActivationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Candidate);
        ArgumentNullException.ThrowIfNull(request.Material);
        ArgumentNullException.ThrowIfNull(request.Reference);
        var candidate = request.Candidate;
        if (candidate.ArtifactId != request.Material.Identity.ArtifactId ||
            request.Reference.ArtifactId != request.Material.Identity.ArtifactId ||
            request.Reference.Scope != WorkflowExecutableReferenceScope.Published ||
            !request.Reference.IsLive(timeProvider.GetUtcNow()) ||
            candidate.WorkflowDefinitionId != request.Reference.DefinitionId ||
            candidate.WorkflowDefinitionVersionId != request.Reference.DefinitionVersionId ||
            candidate.SourceReferenceId != WorkflowActivationReferenceIdentity.Create(candidate.PublicationId))
            throw new ArgumentException("The material publication candidate must match its live published source, logical identity, artifact and activation reference.", nameof(request));
        return await ActivateCoreAsync(candidate, token => activationCoordinator.ActivateMaterialAsync(
            new(candidate.WorkflowDefinitionId, request.Material, request.Reference, candidate.SlotName,
                candidate.PublicationId, Source, candidate.ExpectedSlotRevision), token), materialRequest: true, cancellationToken);
    }

    private async ValueTask<PublicationActivationResult> ActivateCoreAsync(
        PublicationRecord candidate,
        Func<CancellationToken, ValueTask<WorkflowActivationResult>> activate,
        bool materialRequest,
        CancellationToken cancellationToken)
    {
        ValidateCandidate(candidate);
        await publicationStore.SaveAsync(candidate, cancellationToken);

        WorkflowActivationResult activation;
        try
        {
            // Bring the publication the slot names into line before replacing it (#2223): the runtime makes sure its
            // activation serves, and the journal, which may still hold it as a candidate, is updated, because retiring a
            // candidate as the replaced publication would fail.
            var completion = await CompleteAsync(candidate.WorkflowDefinitionId, candidate.SlotName, allowRegistryReplacement: true, cancellationToken);
            if (!completion.Succeeded)
                return new PublicationActivationResult(
                    false,
                    await FailCandidateAsync(candidate, completion.Failure!, cancellationToken),
                    completion.Slot,
                    completion.Failure);

            activation = await activate(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (NotSupportedException exception) when (materialRequest)
        {
            await FailCandidateAsync(candidate,
                new PublicationFailure(PublicationFailureCodes.PublicationActivationRefused, SafeMessage(exception.Message)),
                CancellationToken.None);
            throw;
        }
        catch (WorkflowActivationException exception)
        {
            // The coordinator refused to run the lifecycle. Its own writes did not run, so the journal candidate can
            // still be marked failed while the coordinator's domain exception continues to the caller.
            await FailCandidateAsync(
                candidate,
                new PublicationFailure(PublicationFailureCodes.PublicationActivationRefused, SafeMessage(exception.Message)),
                CancellationToken.None);
            throw;
        }

        if (!activation.Succeeded)
        {
            var failure = MapFailure(activation);
            // A committed slot whose serving acknowledgment is pending still names this candidate.
            // Completion can mark it Active once the selected provider repeats the acknowledgment.
            var failed = activation.Outcome == WorkflowActivationOutcome.CommittedPending &&
                         activation.Slot.ActiveActivationId == candidate.PublicationId
                ? candidate
                : await FailCandidateAsync(candidate, failure, cancellationToken);
            return new PublicationActivationResult(
                false,
                failed,
                activation.Slot,
                failure,
                activation.ReplacedActivationId);
        }

        // The coordinator answers AlreadyActive without minting anything when the slot already serves this version, and the
        // activation it names may be another publication's. Marking the candidate active then would journal a second
        // active record for a reference that was never minted, and nothing would ever retire it.
        if (activation.Outcome == WorkflowActivationOutcome.AlreadyActive &&
            !StringComparer.Ordinal.Equals(activation.Slot.ActiveActivationId, candidate.PublicationId))
            return await ResolveServedByAnotherPublicationAsync(candidate, activation.Slot, cancellationToken);

        var now = timeProvider.GetUtcNow();
        var active = Activated(candidate, now);
        try
        {
            // The candidate's own transition is the last journal write, so a process that stops before it leaves the
            // candidate lagging the slot, which is what CompleteAsync looks for. A completion of this slot on another
            // node may have recorded it first, and a replacement that followed may have retired it already; both leave
            // the journal right.
            await RetireReplacedRecordAsync(candidate, activation.ReplacedActivationId, now, cancellationToken);
            await FinishUnpublishAsync(activation.Slot, now, cancellationToken);
            await CloseInterruptedCandidatesAsync(activation.Slot, now, cancellationToken);
            var recorded = await MarkActiveAsync(candidate, now, cancellationToken);
            if (recorded.Status is not (PublicationStatus.Active or PublicationStatus.Retired))
                throw new InvalidOperationException(
                    $"Publication '{candidate.PublicationId}' did not transition from 'Candidate' to 'Active'; it is '{recorded.Status}'.");
            active = recorded;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The slot has already flipped and serving projections are live. A journal failure must not roll back
            // serving; the slot is runtime authority, and CompleteAsync brings the journal back into line.
            logger?.LogError(
                exception,
                "Publication {PublicationId} of workflow definition {DefinitionId} slot {SlotName} is active, but its publication journal could not be updated to match.",
                candidate.PublicationId,
                candidate.WorkflowDefinitionId,
                candidate.SlotName);
        }

        return new PublicationActivationResult(
            true,
            active,
            activation.Slot,
            ReplacedPublicationId: activation.ReplacedActivationId);
    }

    public ValueTask<PublicationCompletionResult> CompleteAsync(string workflowDefinitionId, string slotName,
        CancellationToken cancellationToken = default) =>
        CompleteAsync(workflowDefinitionId, slotName, allowRegistryReplacement: false, cancellationToken);

    private async ValueTask<PublicationCompletionResult> CompleteAsync(string workflowDefinitionId, string slotName,
        bool allowRegistryReplacement, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowDefinitionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(slotName);

        // The runtime first: the journal may say a publication serves only once its activation does.
        var completion = await activationCoordinator.EnsureServingAsync(workflowDefinitionId, slotName, cancellationToken);
        var slot = completion.Slot;
        if (!completion.Succeeded)
        {
            // A replacement may supersede this slot directly. The old journal record is retired after the switch.
            if (allowRegistryReplacement && completion.FailedStep == WorkflowActivationStep.ActivityRegistration)
                return new(true, slot);
            return new(false, slot, Failure: MapFailure(completion));
        }
        if (slot is not { ActiveActivationId: { } publicationId, Source: { } source } ||
            !source.IsSameOwnerAs(Source) ||
            await publicationStore.FindAsync(publicationId, cancellationToken) is not { } publication)
            return new(true, slot);

        var now = timeProvider.GetUtcNow();

        // A publication the slot names that is already active is the common case and costs one read. One still a
        // candidate, or retired while the slot names it again, lags the slot. Marking it active is the last write, so a
        // process that stops before it leaves it lagging for the next completion.
        if (publication.Status is not (PublicationStatus.Candidate or PublicationStatus.Retired) ||
            !await ServesAsync(slot, publication, cancellationToken))
            return new(true, slot, publication);

        var retired = await PublicationRecordRetirement.RetireReplacedAsync(publicationStore, sourceReferenceStore, slot.SlotId, publicationId, now, cancellationToken);
        await FinishUnpublishAsync(slot, now, cancellationToken);
        var lagged = publication.Status;
        publication = await MarkActiveAsync(publication, now, cancellationToken);
        if (lagged == PublicationStatus.Retired && publication.Status == PublicationStatus.Active)
            publication = await RetireIfSlotMovedAsync(slot, publication, now, cancellationToken);
        logger?.LogWarning(
            "The publication journal of definition {DefinitionId} slot {SlotName} lagged the slot, which an interrupted call left half done: publication {PublicationId} was {LaggedStatus} and is now {Status}, and replaced publications {RetiredPublicationIds} are retired",
            workflowDefinitionId,
            slotName,
            publicationId,
            lagged,
            publication.Status,
            retired);
        return new(true, slot, publication);
    }

    /// <summary>
    /// The slot already serves the candidate's artifact through another activation, which a same-version publish that won a
    /// race, or one that read the slot before it moved, leaves behind. The candidate never serves, so it is recorded as
    /// failed and no second active record exists. The caller asked for the artifact to serve and it does: when the
    /// publication the slot names is active once the journal is brought into line with it, that record is the answer,
    /// as it is for a same-version republish the handler recognises up front. Otherwise nothing proves the artifact
    /// serves under a publication of ours, and the request fails.
    /// </summary>
    private async ValueTask<PublicationActivationResult> ResolveServedByAnotherPublicationAsync(
        PublicationRecord candidate,
        WorkflowActivationSlot served,
        CancellationToken cancellationToken)
    {
        var servedId = served.ActiveActivationId!;
        PublicationFailure failure;
        if (served.Source is { } owner && !owner.IsSameOwnerAs(Source))
            failure = new(
                PublicationFailureCodes.SlotOwnerConflict,
                $"Definition '{candidate.WorkflowDefinitionId}' slot '{candidate.SlotName}' is owned by activation source '{owner.Describe()}'; " +
                $"'{Source.Describe()}' cannot publish to it. Ownership transfer is an explicit operator action.");
        else
        {
            var completion = await CompleteAsync(candidate.WorkflowDefinitionId, candidate.SlotName, cancellationToken);
            if (completion is { Succeeded: true, Publication: { Status: PublicationStatus.Active } publication } &&
                StringComparer.Ordinal.Equals(publication.PublicationId, servedId))
            {
                await FailCandidateAsync(
                    candidate,
                    new(PublicationFailureCodes.ArtifactAlreadyServing, $"Publication '{servedId}' already serves artifact '{candidate.ArtifactId}' in this slot."),
                    cancellationToken);
                return new(true, publication, completion.Slot);
            }

            failure = completion.Failure ?? new(
                PublicationFailureCodes.PublicationActivationFailed,
                $"Definition '{candidate.WorkflowDefinitionId}' slot '{candidate.SlotName}' already serves artifact '{candidate.ArtifactId}' " +
                $"through '{servedId}', which is not an active publication of the slot: it moved on, or it does not serve. " +
                "The candidate was not activated.");
        }

        return new(false, await FailCandidateAsync(candidate, failure, cancellationToken), served, failure);
    }

    private static PublicationFailure MapFailure(WorkflowActivationResult activation) => activation.Conflict switch
    {
        WorkflowActivationConflict.RevisionMismatch =>
            new(PublicationFailureCodes.SlotRevisionConflict, activation.Diagnostic ?? "The publication slot revision changed."),
        WorkflowActivationConflict.ForeignSource =>
            new(PublicationFailureCodes.SlotOwnerConflict, activation.Diagnostic ?? "The activation slot is owned by another activation source."),
        _ when activation.CompensationDiagnostic is not null =>
            new(PublicationFailureCodes.ActivationCompensationFailed, activation.Diagnostic ?? "Publication activation failed and its compensation did not converge."),
        _ => new(MapFailedStep(activation.FailedStep), activation.Diagnostic ?? "Publication activation failed.")
    };

    private static string MapFailedStep(WorkflowActivationStep step) => step switch
    {
        WorkflowActivationStep.ChannelValidation => PublicationFailureCodes.ChannelNotDeclared,
        WorkflowActivationStep.Mapping or WorkflowActivationStep.ActivityRegistration => PublicationFailureCodes.DefinitionUnsupported,
        // An engine host's route or schedule clash with what it serves is a trigger conflict.
        WorkflowActivationStep.ServingCheck => PublicationFailureCodes.TriggerConflict,
        WorkflowActivationStep.ProjectionPreparation => PublicationFailureCodes.ProjectionPreparationFailed,
        WorkflowActivationStep.ProjectionActivation or WorkflowActivationStep.TriggerObserverNotification =>
            PublicationFailureCodes.ProjectionActivationFailed,
        _ => PublicationFailureCodes.PublicationActivationFailed
    };

    private async ValueTask<PublicationRecord> FailCandidateAsync(
        PublicationRecord candidate,
        PublicationFailure failure,
        CancellationToken cancellationToken)
    {
        var current = await publicationStore.FindAsync(candidate.PublicationId, cancellationToken) ?? candidate;
        if (current.Status is not (PublicationStatus.Candidate or PublicationStatus.Active))
            return current;

        var failed = current with
        {
            Status = PublicationStatus.Failed,
            ActivatedAt = null,
            RetiredAt = null,
            Failure = failure
        };
        if (await publicationStore.TryTransitionAsync(failed, current.Status, cancellationToken))
            return failed;

        // The activation that won the slot may have closed the candidate first.
        return await publicationStore.FindAsync(candidate.PublicationId, cancellationToken) is { Status: PublicationStatus.Failed or PublicationStatus.Retired } closed
            ? closed
            : throw new InvalidOperationException($"Publication '{candidate.PublicationId}' did not transition from '{current.Status}' to '{failed.Status}'.");
    }

    /// <summary>
    /// Closes the candidates of a publish that stopped halfway. The switch refuses a candidate that expects an older
    /// revision than the slot has, so none of them can serve anymore. One that did serve has a reference that says so. One whose
    /// reference is live is in the middle of a switch: the in-memory one makes it live before it knows who wins the slot.
    /// </summary>
    private async ValueTask CloseInterruptedCandidatesAsync(WorkflowActivationSlot slot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        foreach (var candidate in (await publicationStore.ListBySlotAsync(slot.SlotId, cancellationToken))
                     .Where(candidate => candidate.Status == PublicationStatus.Candidate &&
                                         candidate.ExpectedSlotRevision < slot.Revision &&
                                         !StringComparer.Ordinal.Equals(candidate.PublicationId, slot.ActiveActivationId)))
        {
            var reference = await FindReferenceAsync(candidate, cancellationToken);
            if (reference is { DeletedAt: null })
                continue;
            if (reference is null or { DeletedReason: WorkflowActivationSwitchRules.NotServingRetireReason })
                await FailCandidateAsync(
                    candidate,
                    new(PublicationFailureCodes.PublicationInterrupted, "The publish stopped before it was activated, and the slot has moved on since."),
                    cancellationToken);
            else
                await PublicationRecordRetirement.RetireAsync(publicationStore, candidate, now, cancellationToken);
        }
    }

    /// <summary>
    /// Retires what an unpublish that stopped after the runtime's switch left active. Only once another activation holds the
    /// slot: until then the unpublish may still fail and serve its publication again.
    /// </summary>
    private async ValueTask FinishUnpublishAsync(WorkflowActivationSlot slot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (slot is { ActiveActivationId: not null, UnpublishedActivationId: { } unpublishedId } &&
            !StringComparer.Ordinal.Equals(slot.ActiveActivationId, unpublishedId) &&
            await publicationStore.FindAsync(unpublishedId, cancellationToken) is { Status: PublicationStatus.Candidate or PublicationStatus.Active } unpublished)
            await PublicationRecordRetirement.RetireUnpublishedAsync(publicationStore, sourceReferenceStore, unpublished, now, cancellationToken);
    }

    private async ValueTask RetireReplacedRecordAsync(
        PublicationRecord candidate,
        string? replacedPublicationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (replacedPublicationId is not { } replacedId ||
            StringComparer.Ordinal.Equals(replacedId, candidate.PublicationId))
            return;

        var replaced = await publicationStore.FindAsync(replacedId, cancellationToken)
            ?? throw new InvalidOperationException($"The replaced publication '{replacedId}' does not exist.");
        await PublicationRecordRetirement.RetireAsync(publicationStore, replaced, now, cancellationToken);
    }

    /// <summary>
    /// The slot still names <paramref name="publication"/> at the revision completion read, and its source reference is
    /// live. Completion has then switched its activation on, so it serves. A retired reference reads as nothing active,
    /// as it does to the coordinator: the activation failed and was compensated.
    /// </summary>
    private async ValueTask<bool> ServesAsync(WorkflowActivationSlot slot, PublicationRecord publication, CancellationToken cancellationToken) =>
        await FindReferenceAsync(publication, cancellationToken) is { DeletedAt: null } &&
        await activationAuthority.FindAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken) is { } current &&
        current.Revision == slot.Revision &&
        StringComparer.Ordinal.Equals(current.ActiveActivationId, slot.ActiveActivationId);

    /// <summary>
    /// Takes back a retired publication that was just marked active when the slot no longer names it. A retired
    /// publication is nobody's replaced record: once the slot moves on, nothing retires it again, so the mark would
    /// otherwise stay. A publication that was a candidate needs no such check, because the activation that replaces it
    /// retires it through the slot's own transitions.
    /// </summary>
    private async ValueTask<PublicationRecord> RetireIfSlotMovedAsync(
        WorkflowActivationSlot slot,
        PublicationRecord publication,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (await activationAuthority.FindAsync(slot.WorkflowDefinitionId, slot.SlotName, cancellationToken) is { } current &&
            StringComparer.Ordinal.Equals(current.ActiveActivationId, publication.PublicationId))
            return publication;

        await PublicationRecordRetirement.RetireAsync(publicationStore, publication, now, cancellationToken);
        return await publicationStore.FindAsync(publication.PublicationId, cancellationToken) ?? publication;
    }

    private async ValueTask<WorkflowExecutableSourceReference?> FindReferenceAsync(PublicationRecord publication, CancellationToken cancellationToken) =>
        publication.SourceReferenceId is { } sourceReferenceId
            ? await sourceReferenceStore.FindAsync(sourceReferenceId, cancellationToken)
            : null;

    /// <summary>
    /// Moves <paramref name="publication"/> to <see cref="PublicationStatus.Active"/> from the status it was read in, and
    /// returns the record as the journal then holds it. When another writer moved it first, that is the record as that
    /// writer left it: a concurrent completion of the same slot makes the same move.
    /// </summary>
    private async ValueTask<PublicationRecord> MarkActiveAsync(PublicationRecord publication, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var active = Activated(publication, now);
        return await publicationStore.TryTransitionAsync(active, publication.Status, cancellationToken)
            ? active
            : await publicationStore.FindAsync(publication.PublicationId, cancellationToken)
              ?? throw new InvalidOperationException($"Publication '{publication.PublicationId}' disappeared while it was being activated.");
    }

    private static PublicationRecord Activated(PublicationRecord publication, DateTimeOffset now) => publication with
    {
        Status = PublicationStatus.Active,
        ActivatedAt = publication.ActivatedAt ?? now,
        RetiredAt = null,
        Failure = null
    };

    private static string SafeMessage(string message) =>
        string.IsNullOrWhiteSpace(message)
            ? "Publication activation failed."
            : message.Length <= 512 ? message : message[..512];

    private static void ValidateCandidate(PublicationRecord candidate)
    {
        if (candidate.Status != PublicationStatus.Candidate)
            throw new ArgumentException("Publication activation requires a Candidate record.", nameof(candidate));
        if (!StringComparer.Ordinal.Equals(
                candidate.SlotId,
                WorkflowActivationSlotIdentity.Create(candidate.WorkflowDefinitionId, candidate.SlotName)))
            throw new ArgumentException("The publication slot identity does not match its definition and slot name.", nameof(candidate));
    }
}
