using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Persistence.Core.Exceptions;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Publishing.Services;

/// <summary>
/// Refuses to delete a workflow version that is published, that comes back when an unpublish is undone, that an unfinished
/// run started from, or that another workflow in one of those states starts.
/// </summary>
/// <remarks>
/// An executable holds everything a run needs, so a delete never breaks a run. The refusal keeps what still runs readable:
/// a person can open the version behind it. A workflow that starts this version and is published at the same moment is not
/// seen, because the lock that keeps a publish and a deletion apart is one per workflow.
/// </remarks>
internal sealed class WorkflowVersionDeletionGuard(
    IWorkflowActivationAuthority slots,
    IWorkflowExecutableSourceReferenceReader references,
    IWorkflowExecutableStore executables,
    IWorkflowDefinitionStore definitions,
    IEnumerable<IWorkflowDefinitionAuthorizer> authorizers,
    TimeProvider timeProvider,
    IUnfinishedWorkflowRunReader? unfinishedRuns = null) : IWorkflowVersionDeletionGuard
{
    public async Task EnsureCanDeleteAsync(WorkflowDefinitionVersion version, CancellationToken cancellationToken = default)
    {
        if (unfinishedRuns is null)
            throw new WorkflowVersionDeletionUnavailableException(version.Id);

        var publications = Published(await references.ListAllByDefinitionVersionAsync(version.Id, cancellationToken));
        var artifacts = publications.Select(publication => publication.ArtifactId).ToHashSet(StringComparer.Ordinal);
        // Versions with the same behaviour share an executable. A run that another workflow started names only the
        // executable, so it counts for each of those versions.
        var use = await FindUseAsync(publications,
            run => run.DefinitionVersionId is { } started ? started == version.Id : artifacts.Contains(run.ArtifactId), cancellationToken);
        if (use is not Use.None)
            throw new WorkflowVersionInUseException(version.Id, use switch
            {
                Use.Published => $"Version {version.Version} is published. Publish another version first.",
                Use.Restorable => $"Version {version.Version} is the version that was unpublished last, so it can still be restored. Publish another version first.",
                _ => $"Version {version.Version} has runs that are not finished. Wait until they finish, or cancel them first."
            });

        if (await FindCallerAsync(version, artifacts, cancellationToken) is var (caller, callerUse))
        {
            var name = await DescribeAsync(caller, cancellationToken);
            throw new WorkflowVersionInUseException(version.Id, callerUse switch
            {
                Use.Published => $"Version {version.Version} is started by {name}. Publish that workflow again first.",
                Use.Restorable => $"Version {version.Version} is started by {name}, which is unpublished but can still be restored. Publish that workflow again, or delete it permanently first.",
                _ => $"Version {version.Version} can still be started by unfinished runs of {name}. Wait until they finish, or cancel them first."
            });
        }
    }

    /// <summary>A workflow that is in use and starts one of the version's executables, directly or through other workflows.</summary>
    private async Task<(string DefinitionId, Use Use)?> FindCallerAsync(WorkflowDefinitionVersion version, IReadOnlySet<string> artifacts, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var needed = new Queue<string>();
        foreach (var artifact in artifacts)
        {
            // A restored version can have the same executable as the old one. Its callers then have a published version of this
            // workflow to show. A copy of the workflow shares the executable too, but is another workflow.
            var publications = Published(await references.ListAllByArtifactAsync(artifact, cancellationToken));
            if (!publications.Any(publication => publication.DefinitionId == version.DefinitionId && publication.DefinitionVersionId != version.Id && publication.IsLive(now)))
                needed.Enqueue(artifact);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (needed.TryDequeue(out var artifact))
            foreach (var caller in await executables.ListCallersAsync(artifact, cancellationToken))
            {
                if (!seen.Add(caller)) continue;
                var publications = Published(await references.ListAllByArtifactAsync(caller, cancellationToken));
                foreach (var definition in publications.GroupBy(publication => publication.DefinitionId, StringComparer.Ordinal))
                {
                    var use = await FindUseAsync([.. definition], run => run.ArtifactId == caller, cancellationToken);
                    // A workflow that was deleted permanently leaves its slot behind, but nobody can restore its publication.
                    if (use is Use.Restorable && await definitions.FindByIdAsync(definition.Key, cancellationToken) is null) continue;
                    if (use is not Use.None) return (definition.Key, use);
                }
                needed.Enqueue(caller);
            }
        return null;
    }

    /// <summary>Names the workflow only to someone who may see it.</summary>
    private async Task<string> DescribeAsync(string definitionId, CancellationToken cancellationToken) =>
        authorizers.ToArray() is [var authorizer] && await authorizer.CanReadAsync(definitionId, cancellationToken) &&
        await definitions.FindByIdAsync(definitionId, cancellationToken) is { } definition
            ? $"workflow '{definition.Name}'"
            : "another workflow";

    /// <summary>What still uses these publications of one workflow.</summary>
    private async Task<Use> FindUseAsync(IReadOnlyCollection<WorkflowExecutableSourceReference> publications,
        Func<UnfinishedWorkflowRun, bool> isTheirRun, CancellationToken cancellationToken)
    {
        if (publications.Count == 0) return Use.None;
        var now = timeProvider.GetUtcNow();
        if (publications.Any(publication => publication.IsLive(now))) return Use.Published;

        var definitionId = publications.First().DefinitionId;
        var activations = publications.Select(publication => publication.ActivationId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var restorable = false;
        foreach (var slot in await slots.ListByDefinitionAsync(definitionId, cancellationToken))
        {
            if (slot.ActiveActivationId is { } active)
            {
                if (activations.Contains(active)) return Use.Published;
            }
            else if (slot.UnpublishedActivationId is { } unpublished && activations.Contains(unpublished)) restorable = true;
        }

        await foreach (var run in unfinishedRuns!.ListAsync(definitionId, cancellationToken))
            if (isTheirRun(run)) return Use.Running;
        return restorable ? Use.Restorable : Use.None;
    }

    private static WorkflowExecutableSourceReference[] Published(IEnumerable<WorkflowExecutableSourceReference> references) =>
        references.Where(reference => reference.Scope == WorkflowExecutableReferenceScope.Published).ToArray();

    private enum Use { None, Published, Restorable, Running }
}
