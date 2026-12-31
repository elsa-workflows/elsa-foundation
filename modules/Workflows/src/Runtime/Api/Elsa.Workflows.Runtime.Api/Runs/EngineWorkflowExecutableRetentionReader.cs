using System.Runtime.CompilerServices;
using Elsa.Actors.Core;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EngineWorkflowExecutableRetentionReader(EngineRuns runs, IPersistenceAccessContextAccessor access,
    EngineTestRuns? testRuns = null, IWorkflowTestScopeStore? testScopes = null,
    IWorkflowExecutionPartitionAccessor? partitions = null) : IWorkflowExecutableRetentionReader
{
    public async ValueTask<IReadOnlyDictionary<string, int>> CountRunsAsync(CancellationToken cancellationToken)
    {
        if (!EngineRunStates.CanReadTenant(access.Current, runs.Tenant)) return new Dictionary<string, int>();

        var counts = new Dictionary<string, int>(await runs.CountByExecutableAsync(cancellationToken), StringComparer.Ordinal);
        await foreach (var run in ListTestRunsAsync(_ => true, cancellationToken))
            counts[run.Workflow] = counts.GetValueOrDefault(run.Workflow) + 1;
        return counts;
    }

    public async ValueTask<bool> IsPinnedAsync(WorkflowExecutableSourceReference source, CancellationToken cancellationToken)
    {
        var context = access.Current;
        if (!EngineRunStates.CanReadTenant(context, runs.Tenant) ||
            (source.TenantId ?? PersistenceScope.DefaultValue) != runs.Tenant.Tenant ||
            source.PublicationScope is not null && source.PublicationScope != context.Scope!) return false;

        // The actor captured the live source. Retirement may change these two facts after the committed birth.
        var digest = EngineSourceStamp.Digest(source with { DeletedAt = null, DeletedReason = null });
        if (source.Scope == WorkflowExecutableReferenceScope.TestRun)
            return await ListTestRunsAsync(run => run.TestStart!.ScopeId == source.SourceReferenceId && run.Workflow == source.ArtifactId &&
                run.Definition == source.DefinitionId && run.TestStart.SourceDigest == digest, cancellationToken).AnyAsync(cancellationToken);

        // Every run that can match has both labels from its birth. A run that an event started has none until its first commit,
        // but its digest is of another record, so it never matches.
        return await runs.ListAsync(source.DefinitionId, source.ArtifactId, cancellationToken)
            .AnyAsync(item => MatchesPublishedSource(item.Run, source, digest), cancellationToken);
    }

    // Expiry can leave a retained run. The inspector remains responsible for refusing retired TestRun sources.
    private async IAsyncEnumerable<WorkflowRunHeader> ListTestRunsAsync(Func<WorkflowRunHeader, bool> include,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (testScopes is null || testRuns is null) yield break;

        var partition = partitions?.Current.Value ?? WorkflowExecutionPartition.DefaultValue;
        var bindings = new Dictionary<string, WorkflowTestScopeRecord?>(StringComparer.Ordinal);
        await foreach (var (view, run) in testRuns.Reads.ListTestRunsAsync(cancellationToken))
        {
            var test = run.TestStart!;
            if (!include(run) || test.ScopeId != test.SourceReferenceId || (test.Tenant ?? PersistenceScope.DefaultValue) != runs.Tenant.Tenant ||
                test.Partition != partition) continue;
            if (!bindings.TryGetValue(test.ScopeId, out var stored))
                bindings[test.ScopeId] = stored = await testScopes.FindAsync(test.ScopeId, cancellationToken);

            var root = view.Header.Parent is null ? view.Header.Ref.Id : test.RootActor;
            if (stored is { IsolatedActor: { } binding } && binding.ActorReference == root &&
                stored.Scope.ScopeId == test.ScopeId && stored.Scope.TenantId == test.Tenant &&
                stored.Scope.Partition.Value == test.Partition && stored.Scope.ExpiresAt == test.ExpiresAt) yield return run;
        }
    }

    private static bool MatchesPublishedSource(WorkflowRunHeader run, WorkflowExecutableSourceReference source, string digest) =>
        run.PublishedStart is { SlotRevision: > 0 } publication && run.Workflow == source.ArtifactId &&
        run.Definition == source.DefinitionId && publication.SourceReferenceId == source.SourceReferenceId &&
        publication.ActivationId == source.ActivationId && publication.SlotId == source.SlotId && publication.SourceDigest == digest;
}
