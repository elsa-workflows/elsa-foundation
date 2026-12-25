using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Services.Executions;

/// <summary>Finds the one live source reference that may start an executable.</summary>
public sealed class WorkflowExecutableStartSourceResolver(
    IWorkflowExecutableSourceReferenceStore sourceReferenceStore, TimeProvider timeProvider)
{
    /// <summary>Resolve ordinary eligibility; unavailable reads retain their cause and artifact/scope context.</summary>
    /// <exception cref="WorkflowExecutableReferenceRejectedException">No unique eligible reference matches.</exception>
    /// <exception cref="WorkflowExecutableSourceReadException">The authoritative reference read failed.</exception>
    public async ValueTask<WorkflowExecutableSourceProvenance?> ResolveAsync(string artifactId,
        WorkflowExecutableSourceSelection? selection, WorkflowExecutableProvenanceRequirement provenanceRequirement,
        WorkflowExecutableReferenceScope requiredScope, CancellationToken cancellationToken)
    {
        var reference = await ResolveReferenceAsync(artifactId, selection, provenanceRequirement, requiredScope, null, cancellationToken);
        return reference is null ? null : WorkflowExecutableSourceProvenance.From(reference);
    }

    internal async ValueTask<WorkflowExecutableSourceReference> ResolvePublishedAsync(string artifactId,
        WorkflowExecutableSourceSelection? selection, PersistenceScope scope, CancellationToken cancellationToken) =>
        await ResolveReferenceAsync(artifactId, selection, WorkflowExecutableProvenanceRequirement.RequireLiveReference,
            WorkflowExecutableReferenceScope.Published, scope, cancellationToken)
        ?? throw new InvalidOperationException("A published start requires a source reference.");

    internal async ValueTask<WorkflowExecutableSourceReference> ResolveDirectTestAsync(string artifactId,
        WorkflowExecutableSourceSelection selection, PersistenceScope scope, CancellationToken cancellationToken) =>
        await ResolveReferenceAsync(artifactId, selection, WorkflowExecutableProvenanceRequirement.RequireLiveReference,
            WorkflowExecutableReferenceScope.TestRun, scope, cancellationToken)
        ?? throw new InvalidOperationException("A Test Run requires a source reference.");

    private async ValueTask<WorkflowExecutableSourceReference?> ResolveReferenceAsync(string artifactId,
        WorkflowExecutableSourceSelection? selection, WorkflowExecutableProvenanceRequirement provenanceRequirement,
        WorkflowExecutableReferenceScope requiredScope, PersistenceScope? shellScope, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyCollection<WorkflowExecutableSourceReference> references;
        try { references = await sourceReferenceStore.ListAllByArtifactAsync(artifactId, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (WorkflowExecutableSourceReadException) { throw; }
        catch (Exception exception) { throw new WorkflowExecutableSourceReadException(artifactId, requiredScope, exception); }
        if (shellScope is not null)
            references = references.Where(reference => (reference.TenantId ?? PersistenceScope.DefaultValue) == shellScope.Value &&
                (reference.PublicationScope is null || reference.PublicationScope == shellScope)).ToArray();
        return ResolveKnown(references, artifactId, selection, provenanceRequirement, requiredScope, timeProvider.GetUtcNow());
    }

    private static WorkflowExecutableSourceReference? ResolveKnown(IReadOnlyCollection<WorkflowExecutableSourceReference> references,
        string artifactId, WorkflowExecutableSourceSelection? selection, WorkflowExecutableProvenanceRequirement provenanceRequirement,
        WorkflowExecutableReferenceScope requiredScope, DateTimeOffset now)
    {
        if (references.Count == 0)
        {
            if (selection is null &&
                provenanceRequirement == WorkflowExecutableProvenanceRequirement.AllowReferenceLessLegacy)
                return null;

            throw new WorkflowExecutableReferenceRejectedException(
                artifactId,
                requiredScope,
                selection is null
                    ? WorkflowExecutableReferenceRejectionReason.NoLiveReference
                    : WorkflowExecutableReferenceRejectionReason.SelectionNotFound);
        }

        var scopedReferences = references.Where(reference => reference.Scope == requiredScope).ToArray();
        var selectedReferences = Select(scopedReferences, selection);
        var liveReferences = selectedReferences
            .Where(reference => reference.IsLive(now))
            .OrderBy(reference => reference.SourceReferenceId, StringComparer.Ordinal)
            .ToArray();

        if (liveReferences.Length == 1)
            return liveReferences[0];

        if (liveReferences.Length > 1)
            throw new WorkflowExecutableReferenceRejectedException(
                artifactId,
                requiredScope,
                WorkflowExecutableReferenceRejectionReason.Ambiguous);

        if (selection is not null && selectedReferences.Length == 0)
            throw new WorkflowExecutableReferenceRejectedException(
                artifactId,
                requiredScope,
                WorkflowExecutableReferenceRejectionReason.SelectionNotFound);

        // No live reference of the required scope. Distinguish the test-run-lapsed case (a non-retired reference
        // that is present but past its expiry) from the absent/retired/wrong-scope case, so an expired test run is
        // reported honestly rather than as an unpublished artifact.
        var expired = selectedReferences.Any(reference => reference.DeletedAt is null && reference.IsExpired(now));
        throw new WorkflowExecutableReferenceRejectedException(
            artifactId,
            requiredScope,
            expired ? WorkflowExecutableReferenceRejectionReason.Expired : WorkflowExecutableReferenceRejectionReason.NoLiveReference);
    }

    private static WorkflowExecutableSourceReference[] Select(
        WorkflowExecutableSourceReference[] references,
        WorkflowExecutableSourceSelection? selection)
    {
        if (selection is null)
            return references;
        if (selection.SourceReferenceId is { } sourceReferenceId)
            return references.Where(reference => StringComparer.Ordinal.Equals(reference.SourceReferenceId, sourceReferenceId)).ToArray();

        return references
            .Where(reference => selection.ActivationId is null || StringComparer.Ordinal.Equals(reference.ActivationId, selection.ActivationId))
            .Where(reference => selection.SlotId is null || StringComparer.Ordinal.Equals(reference.SlotId, selection.SlotId))
            .ToArray();
    }
}
