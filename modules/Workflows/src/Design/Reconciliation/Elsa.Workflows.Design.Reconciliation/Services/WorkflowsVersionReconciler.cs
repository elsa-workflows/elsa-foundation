using Elsa.Activities;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Constants;
using Elsa.Primitives.Enums;
using Elsa.Primitives.Versioning;
using Elsa.Serialization.Core;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Core.Reconciliation;
using Elsa.Workflows.Design.Reconciliation.Options;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Design.Reconciliation.Services;

/// <summary>
/// Workflow-side reconciler. Each pass publishes <see cref="WorkflowVersionsReconciling"/>
/// to gather candidate versions from source modules, then upserts the catalog. Mirrors the
/// Activities-side reconciler pattern. Full content-hash enforcement of the Model X reconciliation policy waits on persisted
/// provenance/hash fields; until they land, duplicate detection falls back to
/// the configured <see cref="DuplicateHandling"/> mode, and a same-<c>(id, version)</c>-different-content
/// case is <em>surfaced</em> by recomputing and comparing the canonical serialization of the incoming
/// and stored state (logged now; a dedicated hash-mismatch throw arrives with the persisted hash).
/// </summary>
/// <remarks>
/// Each version the catalog does not hold yet passes <see cref="DraftValidationGate"/>, the gate a draft passes at promotion,
/// before anything is written for it. A refused item is treated like an outdated one: nothing is materialized for it, its
/// claim does not reach <see cref="WorkflowVersionsReconciled"/>, and the pass logs a value-free warning per error and
/// goes on, so a refusal never fails the pass or keeps the host from becoming ready. The source can then correct the
/// item under the same version.
/// </remarks>
public sealed class WorkflowsVersionReconciler(
    ILogger<WorkflowsVersionReconciler> logger,
    IInlineEventPublisher eventPublisher,
    IOptions<WorkflowVersionReconcilerOptions> options,
    IWorkflowDefinitionStore definitionStore,
    IWorkflowDefinitionVersionStore versionStore,
    IMaterializeWorkflowDefinitionCommand materializeDefinitionCommand,
    IMaterializeWorkflowDefinitionVersionCommand materializeVersionCommand,
    ISaveWorkflowDefinitionCommand saveDefinitionCommand,
    IPayloadSerializer payloadSerializer,
    TimeProvider? timeProvider = null,
    IActivityRegistry? activityRegistry = null
)
    : IWorkflowVersionReconciler
{
    /// <summary>
    /// Writes of one definition's metadata, the first included, before a pass gives up on lost races and fails with
    /// the last one.
    /// </summary>
    public const int MaxMetadataConvergenceAttempts = 8;

    /// <summary>The wait after a lost race, multiplied by the number of the attempt that lost it.</summary>
    private static readonly TimeSpan MetadataRetryBackoff = TimeSpan.FromMilliseconds(25);

    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public async Task Reconcile(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var @event = new WorkflowVersionsReconciling();
        await eventPublisher.Publish(@event, cancellationToken);

        var reconciled = new HashSet<(string DefinitionId, string SemVerSortKey)>();

        foreach (var version in @event.Versions)
        {
            if (await ReconcileVersion(version, cancellationToken))
                reconciled.Add((version.DefinitionId, SemVer.ToSortKey(version.Version)));
        }

        // A version skipped as outdated was never reconciled, so its claim must not
        // travel on. Publish-on-reconcile picks the latest opted-in claim per definition and publishes
        // that version row; carrying a skipped v1 while the catalog already holds v2 would move the
        // active slot backward onto the older executable. Claims pair with their version by
        // (definition, sort key) — the same identity the reconciler and the version store compare on.
        var reconciledClaims = @event.Claims
            .Where(claim => reconciled.Contains((claim.DefinitionId, claim.SemVerSortKey)))
            .ToArray();

        // Pass completed without error ⇒ notify independent subscribers (Sequential, so e.g. the
        // publish-on-reconcile step finishes inside this startup task, before readiness turns ready).
        // A failed pass throws out of the loop above and this is never published.
        await eventPublisher.Publish(new WorkflowVersionsReconciled(reconciledClaims), cancellationToken);
    }

    /// <summary>
    /// Reconciles one contributed version. Returns <c>true</c> when the version is authoritative for its
    /// definition — materialized here, or already present and verified as the current version — and
    /// <c>false</c> when it was skipped as outdated or refused by validation. The caller
    /// uses that to decide whether the version's provenance claim reaches <see cref="WorkflowVersionsReconciled"/>.
    /// </summary>
    private async Task<bool> ReconcileVersion(IWorkflowDefinitionVersion version, CancellationToken cancellationToken)
    {
        var definitionId = version.DefinitionId;
        var candidateSortKey = SemVer.ToSortKey(version.Version);

        // Gate every catalog mutation — including the definition-metadata apply — behind the
        // outdated-version skip. Passing this check guarantees `latest is null || candidate >= latest`,
        // which IS the "apply metadata only from the newest version" gate (latest-wins). A
        // stale/older git entry therefore reaches nothing below and cannot overwrite current metadata.
        var latestVersion = await versionStore.FindLatestVersionAsync(definitionId, cancellationToken);
        if (latestVersion is not null && string.CompareOrdinal(candidateSortKey, latestVersion.SemVerSortKey) < 0)
        {
            LogSkipOutdated(definitionId, version.Version);
            return false;
        }

        // Judged before anything is written for the item, so a refused item leaves no definition
        // record, metadata update or version row behind. A stored version is immutable, so judging it again would only
        // keep its source from renaming or deleting the definition, for example after an activity was uninstalled.
        if (latestVersion?.SemVerSortKey != candidateSortKey)
        {
            var refusals = await FindBlockingErrors(version, cancellationToken);
            if (refusals.Count > 0)
            {
                LogRefused(definitionId, version.Version, refusals);
                return false;
            }
        }

        var definition = await FindDefinition(definitionId, cancellationToken);
        if (definition is null)
        {
            // First materialized here, from a source ⇒ the source owns the definition's lifecycle
            // metadata, including the DeletedAt soft-delete flag (see UpdateDefinitionMetadata).
            var sourceOwned = WorkflowDefinition.From(version.Definition);
            sourceOwned.IsSourceOwned = true;
            await materializeDefinitionCommand.Execute(
                WorkflowReconciliationOperationKeys.Definition(definitionId),
                sourceOwned,
                cancellationToken);
        }
        else
        {
            await UpdateDefinitionMetadata(
                definition,
                version.Definition,
                cancellationToken);
        }

        var versionExists = await VersionExists(definitionId, candidateSortKey, cancellationToken);
        if (!versionExists)
        {
            await materializeVersionCommand.Execute(
                WorkflowReconciliationOperationKeys.Version(definitionId, candidateSortKey),
                WorkflowDefinitionVersion.From(version),
                cancellationToken);
            return true;
        }

        await SurfaceContentMismatch(definitionId, candidateSortKey, version, cancellationToken);
        HandleDuplicate(definitionId, version.Version);
        // Already present and not outdated ⇒ authoritative. Its claim must still travel, or an
        // unchanged source would stop republishing across restarts (publish-on-reconcile idempotency
        // relies on the claim arriving and the handler's already-published pre-check skipping it).
        return true;
    }

    private async Task<IReadOnlyList<ValidationError>> FindBlockingErrors(IWorkflowDefinitionVersion version, CancellationToken cancellationToken)
    {
        var candidate = new WorkflowDefinitionDraft { Id = version.Id, WorkflowDefinitionId = version.DefinitionId, State = version.State };

        // The shielded gate reports a throwing validator as an error, so one item cannot fail the pass for the others.
        var errors = await eventPublisher.TryDeriveValidationErrorsAsync(candidate, cancellationToken);
        return errors.Where(error => error.Severity != ValidationSeverities.Warning).ToArray();
    }

    /// <summary>
    /// Applies the incoming source's mutable definition-level metadata (name, description, soft-delete) to
    /// an already-persisted definition, and never touches any <see cref="WorkflowDefinitionVersion"/>: versions
    /// are immutable and retention-authoritative, whereas name/description/<c>DeletedAt</c> are latest-wins.
    /// Idempotent per desired state: it writes only when a value actually changed, and each write
    /// gets a key no earlier write used (<see cref="WorkflowReconciliationOperationKeys.DefinitionMetadataWrite"/>),
    /// so any sequence of changes at one version, a change back included, converges (#2187). A write that loses a
    /// race to another writer reads the definition again and compares afresh, up to
    /// <see cref="MaxMetadataConvergenceAttempts"/> attempts with a short backoff.
    /// Latest-wins soft-delete is scoped to <see cref="WorkflowDefinition.IsSourceOwned"/> definitions:
    /// a source can never flip <c>DeletedAt</c> on a catalog-authored (Studio) definition.
    /// Runs for every <see cref="Contracts.IWorkflowReconciliationSource"/>, not only git, and only for the
    /// authoritative (newest) version thanks to the caller's outdated-version gate.
    /// </summary>
    private async Task UpdateDefinitionMetadata(
        WorkflowDefinition persisted,
        IWorkflowDefinition incoming,
        CancellationToken cancellationToken)
    {
        var definitionId = persisted.Id;
        for (var attempt = 1; ; attempt++)
        {
            var desired = DesiredMetadata(persisted, incoming);
            if (desired is null)
                return;

            try
            {
                await saveDefinitionCommand.Execute(
                    WorkflowReconciliationOperationKeys.DefinitionMetadataWrite(definitionId),
                    desired,
                    cancellationToken);
                LogMetadataUpdated(definitionId);
                return;
            }
            catch (DesignPersistenceException exception) when (
                exception.FailureKind == DesignPersistenceFailureKind.Concurrency && attempt < MaxMetadataConvergenceAttempts)
            {
                // A lost race: typically another node applied the same change between this pass's read and its
                // write, so the write failed the row's LastModifiedAt check. Its key is its own, so no marker
                // exists to replay. Read the row again and compare afresh: write nothing when it already matches,
                // and write again under a new key when it does not. The atomic writer clears the change tracker
                // when a write fails, so the read returns the committed row. Any other failure, and the last lost
                // race, propagate unchanged.
                await Task.Delay(MetadataRetryBackoff * attempt, clock, cancellationToken);
                var current = await FindDefinition(definitionId, cancellationToken);
                if (current is null)
                    throw; // The race was lost to a delete, which leaves nothing to compare against.

                persisted = current;
            }
        }
    }

    /// <summary>
    /// Returns the definition as the source wants it, or <c>null</c> when the stored metadata already matches. The
    /// result is a copy, so a failed write leaves <paramref name="persisted"/> exactly as it was read.
    /// </summary>
    private WorkflowDefinition? DesiredMetadata(WorkflowDefinition persisted, IWorkflowDefinition incoming)
    {
        // Reconcile soft-delete as a latest-wins flag: set when the source marks it deleted and it is
        // currently live; clear (un-delete) when the source reports it live and it is currently deleted.
        // A source never deletes a version row (retention authority) — only this definition-level flag moves,
        // and only on definitions the source materialized itself (IsSourceOwned): a catalog-authored
        // definition's lifecycle belongs to the catalog, so a source's delete intent is ignored on it.
        var incomingDeleted = incoming.DeletedAt is not null;
        var persistedDeleted = persisted.DeletedAt is not null;
        var deletedChanged = incomingDeleted != persistedDeleted;

        if (deletedChanged && !persisted.IsSourceOwned)
        {
            LogIgnoredSoftDeleteOnUnownedDefinition(persisted.Id, incomingDeleted);
            deletedChanged = false;
        }

        if (persisted.Name == incoming.Name && persisted.Description == incoming.Description && !deletedChanged)
            return null;

        var desired = (WorkflowDefinition)persisted.ShallowClone();
        desired.Name = incoming.Name;
        desired.Description = incoming.Description;
        if (deletedChanged)
            desired.DeletedAt = incomingDeleted ? incoming.DeletedAt ?? DateTimeOffset.UtcNow : null;
        return desired;
    }

    /// <summary>
    /// Content-mismatch safety net (the Model X reconciliation policy): a same-<c>(id, version)</c> whose
    /// incoming canonical state differs from the stored one is a broken source. Until versions carry a persisted
    /// content hash to compare against, this recomputes the canonical serialization of both the incoming
    /// and stored state and <em>logs</em> a warning on divergence (a throw arrives with the persisted
    /// hash). Best-effort: a stored version whose state can't be loaded is skipped silently. A version stored before this
    /// host was upgraded holds the activity versions of that time, so they are moved to the installed ones first.
    /// </summary>
    private async Task SurfaceContentMismatch(string definitionId, string candidateSortKey, IWorkflowDefinitionVersion incoming, CancellationToken cancellationToken)
    {
        var stored = (await versionStore.ListByDefinitionAsync(definitionId, cancellationToken))
            .FirstOrDefault(v => v.SemVerSortKey == candidateSortKey);
        if (stored?.State is null || incoming.State is null)
            return;

        var storedState = ActivityPins.MoveToInstalled(payloadSerializer.SerializeToElement(stored.State), activityRegistry).Json;
        if (!Elsa.Serialization.Core.JsonCanonicalForm.EqualsJson(payloadSerializer.Serialize(incoming.State), storedState.GetRawText()))
            LogContentMismatch(definitionId, incoming.Version);
    }

    private void HandleDuplicate(string definitionId, string version)
    {
        switch (options.Value.DuplicateHandling)
        {
            case DuplicateHandling.Throw:
                throw new InvalidOperationException($"Workflow definition version '{definitionId}' v{version} already exists");

            case DuplicateHandling.Skip:
                LogSkipDuplicate(definitionId, version);
                break;

            default:
                break;
        }
    }

    private void LogSkipDuplicate(string definitionId, string version)
    {
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Skipping duplicate workflow definition '{def}' v{v}", definitionId, version);
    }

    private void LogSkipOutdated(string definitionId, string version)
    {
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Skipping outdated workflow definition '{def}' v{v}", definitionId, version);
    }

    private void LogRefused(string definitionId, string version, IReadOnlyList<ValidationError> refusals)
    {
        // A validator's message can quote authored content, so only the rule and the place it was broken are logged. Two
        // messages never do, and say what to do: which activity to install, and what to use in place of a credential.
        foreach (var refusal in refusals)
        {
            if (refusal.Type is ValidationCategories.UnknownActivityVersion or CredentialInputBinding.RuleId)
                logger.LogWarning(
                    "Skipping workflow definition '{def}' v{v}: {rule} at '{path}': {message}",
                    definitionId, version, refusal.Type, refusal.Path, refusal.Message);
            else
                logger.LogWarning(
                    "Skipping workflow definition '{def}' v{v}: {rule} at '{path}'",
                    definitionId, version, refusal.Type, refusal.Path);
        }
    }

    private void LogIgnoredSoftDeleteOnUnownedDefinition(string definitionId, bool incomingDeleted)
    {
        logger.LogWarning(
            "A reconciliation source reported workflow definition '{def}' as {state}, but the definition is not source-owned (catalog-authored). The soft-delete flag was left unchanged.",
            definitionId, incomingDeleted ? "deleted" : "live");
    }

    private void LogMetadataUpdated(string definitionId)
    {
        if (logger.IsEnabled(LogLevel.Information))
            logger.LogInformation("Updated metadata for workflow definition '{def}'", definitionId);
    }

    private void LogContentMismatch(string definitionId, string version)
    {
        // Warning, not throw: the version has no persisted hash yet to enforce against.
        logger.LogWarning(
            "Workflow definition '{def}' v{v} exists with different content than the incoming source entry — a broken source (same logical identity, different content). Reconciliation left the stored version unchanged.",
            definitionId, version);
    }

    private async Task<bool> VersionExists(string definitionId, string sortKey, CancellationToken cancellationToken)
    {
        return await versionStore.ExistsAsync(definitionId, sortKey, cancellationToken);
    }

    private async Task<WorkflowDefinition?> FindDefinition(string definitionId, CancellationToken cancellationToken)
    {
        return await definitionStore.FindByIdAsync(definitionId, cancellationToken);
    }
}
