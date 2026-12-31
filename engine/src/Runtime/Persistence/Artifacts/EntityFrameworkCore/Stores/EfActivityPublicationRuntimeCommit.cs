using System.Data.Common;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

/// <summary>
/// The Runtime half of a reusable-activity publication: the executable activity template and the source
/// reference that retains it, committed together in one Runtime-context transaction (phase one).
/// </summary>
/// <remarks>
/// The two are idempotent in different ways, and the difference is what keeps an interrupted publication
/// finishable. The template is content-addressed, so an identical one already present needs nothing. The
/// source reference is create-only, so a naive repeat would conflict on it; a live reference carrying this
/// publication's own artifact is therefore recognised as phase one already done, while one bound to a different
/// artifact remains a conflict. Both writes go through the Runtime artifact stores' own staging, so the rows are
/// exactly the ones those stores read back.
/// </remarks>
public sealed class EfActivityPublicationRuntimeCommit
{
    // A racing publication committed first, or advanced the revisions this one read. Hosts that start together publish
    // the same activities, so this is ordinary. The next attempt re-reads the winner: the same material is adopted,
    // anything else surfaces as a conflict.
    private static readonly EfWriteRetry Commits = new(
        EfWriteRetry.DefaultMaxAttempts,
        exception => EfRelationalExceptionClassifier.IsSaveConflict(
            exception, EfWriteConflict.Concurrency | EfWriteConflict.UniqueKey | EfWriteConflict.Transient));
    private readonly RuntimeDbContext context;
    private readonly EfExecutableActivityTemplateStore templates;
    private readonly EfWorkflowExecutableSourceReferenceStore sourceReferences;

    public EfActivityPublicationRuntimeCommit(
        IExecutableActivityTemplateStore templates,
        IWorkflowExecutableSourceReferenceStore sourceReferences)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(sourceReferences);
        // Writing template rows into this context while reads resolve another backend would misfile the
        // publication silently, so a composition that is not EF for both artifact kinds is refused here.
        this.templates = templates as EfExecutableActivityTemplateStore ?? throw new InvalidOperationException(
            $"EF activity publication requires the EF Runtime executable-template store, but '{templates.GetType().FullName}' is registered.");
        this.sourceReferences = sourceReferences as EfWorkflowExecutableSourceReferenceStore ?? throw new InvalidOperationException(
            $"EF activity publication requires the EF Runtime source-reference store, but '{sourceReferences.GetType().FullName}' is registered.");
        if (!ReferenceEquals(this.templates.Context, this.sourceReferences.Context))
            throw new InvalidOperationException("The Runtime template and source-reference stores must share one context to commit together.");
        context = this.templates.Context;
    }

    /// <summary>
    /// Commits <paramref name="template"/> and <paramref name="reference"/> atomically.
    /// </summary>
    /// <returns><c>true</c> when material/reference creation was needed; <c>false</c> when phase one was already done.
    /// Coordination revisions still advance when existing material is adopted.</returns>
    /// <remarks>Requires a clean Runtime context with no caller transaction. Admission uses the selected
    /// template provider's clock and preserves the complete winning live source payload except retry timestamps.</remarks>
    /// <exception cref="InvalidOperationException">
    /// The template id or hash is bound to different content, or the source reference id is bound to different
    /// material.
    /// </exception>
    public ValueTask<bool> CommitAsync(
        ExecutableActivityTemplate template,
        WorkflowExecutableSourceReference reference,
        CancellationToken cancellationToken = default) =>
        CommitWithDependenciesAsync(template, reference, [], cancellationToken);

    /// <summary>Commits a publication with immutable leaf dependencies admitted by its catalog owner.</summary>
    public async ValueTask<bool> CommitWithDependenciesAsync(ExecutableActivityTemplate template,
        WorkflowExecutableSourceReference reference, IReadOnlyList<ExecutableActivityTemplate> admittedLeaves,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(admittedLeaves);
        if (admittedLeaves.Count > 0)
        {
            var dependencies = template.DirectDependencies.Select(x => (x.TemplateId, x.TemplateHash)).ToHashSet();
            foreach (var leaf in admittedLeaves)
            {
                if (leaf.DirectDependencies.Count != 0 || leaf.ClosedTemplates.Count != 0 ||
                    !dependencies.Remove((leaf.TemplateId, leaf.TemplateHash)))
                    throw new ArgumentException("An imported leaf must match one exact direct template dependency.", nameof(admittedLeaves));
            }
        }

        var result = await CommitCoreAsync(template, reference, templates.PublicationClock, admittedLeaves, cancellationToken);
        return result.Created;
    }

    internal async ValueTask<WorkflowExecutableSourceReference> CommitLiveReferenceAsync(ExecutableActivityTemplate template,
        WorkflowExecutableSourceReference reference, TimeProvider clock, CancellationToken cancellationToken)
    {
        var result = await CommitCoreAsync(template, reference, clock, [], cancellationToken);
        return result.Reference;
    }

    private async ValueTask<(bool Created, WorkflowExecutableSourceReference Reference)> CommitCoreAsync(
        ExecutableActivityTemplate template, WorkflowExecutableSourceReference reference, TimeProvider? liveClock,
        IReadOnlyList<ExecutableActivityTemplate> admittedLeaves, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(reference);
        cancellationToken.ThrowIfCancellationRequested();
        templates.RequireMaintenanceBoundary();
        if (!StringComparer.Ordinal.Equals(reference.ArtifactId, template.TemplateId))
            throw new ArgumentException("A publication's source reference must retain the template it is published with.", nameof(reference));

        var capturedTemplates = templates.WithAccess(new FixedAccess(templates.AccessContext));
        var capturedReferences = sourceReferences.WithAccess(new FixedAccess(sourceReferences.AccessContext));
        if (capturedTemplates.PublicationScope != capturedReferences.ScopeForPublication(reference))
            throw new InvalidOperationException("Template publication requires one captured persistence scope for material and source reference.");

        return await Commits.RunAsync(context, async () =>
        {
            context.ChangeTracker.Clear();
            try
            {
                await using var transaction = await RuntimeArtifactEfPersistenceBoundary.QueryAsync(
                    context, "publishing", template.TemplateId, () => context.Database.BeginTransactionAsync(cancellationToken));
                // The imported leaf and the dependency fence become visible in the same transaction.
                foreach (var leaf in admittedLeaves)
                    await capturedTemplates.StageCreateAsync(leaf, cancellationToken);
                var createsTemplate = await capturedTemplates.StageCreateAsync(template, cancellationToken);
                var source = await capturedReferences.StageCreateOrAdoptAsync(reference, cancellationToken, liveClock);
                // Adoption must advance native material authority too: a stale collector must lose its
                // template revision check even when this publication reuses an existing immutable row.
                await capturedTemplates.StagePublicationFencesAsync(template, cancellationToken);
                EnsureLive();
                if (context.ChangeTracker.HasChanges())
                    await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                        context, "publishing", template.TemplateId, () => context.SaveChangesAsync(cancellationToken));
                EnsureLive();
                await RuntimeArtifactEfPersistenceBoundary.ExecuteAsync(
                    context, "publishing", template.TemplateId, () => transaction.CommitAsync(cancellationToken));
                return (createsTemplate || source.Created, source.Reference);

                void EnsureLive()
                {
                    if (liveClock is not null && (!reference.IsLive(liveClock.GetUtcNow()) || !source.Reference.IsLive(liveClock.GetUtcNow())))
                        throw new InvalidOperationException("The template source reference expired before its commit.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (RuntimeArtifactEntityFrameworkPersistenceException) { throw; }
            catch (Exception exception) when (exception is IOException or OperationCanceledException || EfRelationalExceptionClassifier.IsProviderFailure(exception))
            {
                if (Commits.ShouldRetry(context, exception))
                    throw;
                throw new RuntimeArtifactEntityFrameworkPersistenceException(
                    "publishing",
                    template.TemplateId,
                    $"The EF runtime artifact store failed while publishing activity template '{template.TemplateId}'.",
                    exception);
            }
            finally
            {
                context.ChangeTracker.Clear();
            }
        }, lastConflict => throw new InvalidOperationException(
            $"The Runtime material of activity template '{template.TemplateId}' changed concurrently and did not settle after {Commits.MaxAttempts} attempts.",
            lastConflict), cancellationToken);
    }
    private sealed class FixedAccess(PersistenceAccessContext snapshot) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => snapshot;
    }

}
