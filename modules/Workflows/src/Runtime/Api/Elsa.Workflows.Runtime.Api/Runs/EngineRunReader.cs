using System.Runtime.CompilerServices;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;

namespace Elsa.Workflows.Runtime.Api;

internal sealed class EngineRunReader(EngineRuns runs, IWorkflowExecutableStore executables, IPersistenceAccessContextAccessor access,
    EngineTestRuns? testRuns = null,
    IWorkflowTestScopeStore? testScopes = null, IWorkflowExecutionPartitionAccessor? partitions = null, TimeProvider? clock = null)
    : IWorkflowRetainedRunSource
{
    internal sealed record Run(WorkflowExecutionState State, WorkflowRunHeader Header, WorkflowExecutable? Executable,
        ActorView View, EngineRuns? IsolatedReads = null);

    internal ValueTask<ActorTerminalOutput?> ReadTerminalOutputAsync(Run run, bool includeValues, CancellationToken cancellationToken) =>
        run.State is { Status: WorkflowExecutionStatus.Completed, CompletedAt: { } ended }
            ? (run.IsolatedReads ?? runs).ReadTerminalOutputAsync(new ActorRef(run.State.WorkflowExecutionId),
                ended.ToUnixTimeMilliseconds(), includeValues, cancellationToken)
            : ValueTask.FromResult<ActorTerminalOutput?>(null);

    async IAsyncEnumerable<WorkflowExecutionState?> IWorkflowRetainedRunSource.ReadAsync(string tenant,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (tenant != runs.Tenant.Tenant || !EngineRunStates.CanReadTenant(access.Current, runs.Tenant)) yield break;

        var identities = new Dictionary<string, WorkflowExecutableIdentity?>(StringComparer.Ordinal);
        await foreach (var candidate in runs.ListCandidatesAsync(definition: null, isolated: false, cancellationToken))
            yield return candidate is { } selected ? await ProjectAsync(selected.View, selected.Run) : null;

        if (testRuns is not { Reads: { } isolated } || testScopes is null) yield break;
        await foreach (var candidate in isolated.ListCandidatesAsync(definition: null, isolated: true, cancellationToken))
            yield return candidate is { } selected && await HasTestScopeAsync(selected.View.Header, selected.Run.TestStart, tenant, cancellationToken)
                ? await ProjectAsync(selected.View, selected.Run)
                : null;

        async ValueTask<WorkflowExecutionState> ProjectAsync(ActorView view, WorkflowRunHeader run)
        {
            if (!identities.TryGetValue(run.Workflow, out var identity))
                identities[run.Workflow] = identity = (await executables.FindAsync(run.Workflow, cancellationToken))?.Identity;
            return EngineRunStates.From(view, run, identity, tenant);
        }
    }

    internal async ValueTask<Run?> GetAsync(string id, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (access.Current is not { AccessPolicy: PersistenceAccessPolicy.Ordinary, AcrossScopes: false, Scope.Value: { } tenant })
            return null;
        if (tenant != runs.Tenant.Tenant) return null;
        var actor = new ActorRef(id);
        var (missing, found) = await runs.GetAsync(actor, cancellationToken);
        if (missing)
        {
            if (testRuns is { Reads: { } isolated })
            {
                var test = await isolated.GetAsync(actor, cancellationToken);
                if (!test.Missing)
                {
                    if (test.Run is not { } selected || !await HasTestScopeAsync(selected.View.Header, selected.Run.TestStart, tenant, cancellationToken))
                        return null;
                    var testExecutable = await executables.FindAsync(selected.Run.Workflow, cancellationToken);
                    return new Run(EngineRunStates.From(selected.View, selected.Run, testExecutable?.Identity, tenant),
                        selected.Run, testExecutable, selected.View, isolated);
                }
            }
            return null;
        }
        if (found is not { Run.TestStart: null } engine) return null;

        var (view, run) = engine;
        var executable = await executables.FindAsync(run.Workflow, cancellationToken);
        return new Run(EngineRunStates.From(view, run, executable?.Identity, tenant), run, executable, view);
    }

    internal async ValueTask<Run?> GetActivityTestAsync(WorkflowTestScopeRecord scope,
        ActivityTestRunSource source, CancellationToken token)
    {
        var exact = scope.Scope;
        if (testRuns is not { Reads: { } isolated } || testScopes is null ||
            !EngineRunStates.CanReadTenant(access.Current, runs.Tenant) ||
            (exact.TenantId ?? PersistenceScope.DefaultValue) != runs.Tenant.Tenant ||
            exact.Partition.Value != (partitions?.Current.Value ?? WorkflowExecutionPartition.DefaultValue) ||
            scope.IsolatedActor is not { } binding)
            return null;

        var actor = new ActorRef(binding.ActorReference);
        var found = await isolated.GetAsync(actor, token);
        if (found.Run is not { View.Header.Parent: null, Run: { Model: NativeExecutionModel.ModelKey, TestStart: { } selected } } root ||
            root.Run.Workflow != source.ArtifactId || root.Run.Definition != source.DefinitionId ||
            !IPublishedActivityTestRunReader.IsActivitySource(source.Kind) || selected.SourceKind != source.Kind ||
            selected.SourceId != source.SourceId || selected.DefinitionVersionId != source.VersionId || selected.ScopeId != exact.ScopeId ||
            selected.SourceReferenceId != exact.ScopeId || selected.Tenant != exact.TenantId ||
            selected.Partition != exact.Partition.Value || selected.ExpiresAt != exact.ExpiresAt)
            return null;

        // Expiry closes admission, while result inspection through the retained receipt
        // can still see the exact bound root as long as its evidence is retained.
        var current = await testScopes.FindAsync(exact.ScopeId, token);
        if (current is null || current.IsolatedActor != binding || !WorkflowTestScope.ContextEquals(current.Scope, exact))
            return null;

        var executable = await executables.FindAsync(source.ArtifactId, token);
        return new Run(EngineRunStates.From(root.View, root.Run, executable?.Identity, runs.Tenant.Tenant),
            root.Run, executable, root.View, isolated);
    }

    private async ValueTask<bool> HasTestScopeAsync(ActorHeader header, WorkflowTestStart? test, string tenant, CancellationToken token)
    {
        if (test is null || testScopes is null || test.ScopeId != test.SourceReferenceId ||
            (test.Tenant ?? PersistenceScope.DefaultValue) != tenant ||
            test.Partition != (partitions?.Current.Value ?? WorkflowExecutionPartition.DefaultValue) ||
            test.ExpiresAt <= (clock ?? TimeProvider.System).GetUtcNow() &&
                (header.Parent is not null || !IPublishedActivityTestRunReader.IsActivitySource(test.SourceKind)))
            return false;
        var stored = await testScopes.FindAsync(test.ScopeId, token);
        // The attached-birth transaction proved this stamp against the actual provider parent and the durable root binding.
        var root = header.Parent is null ? header.Ref.Id : test.RootActor;
        return stored is { IsolatedActor: { } binding } && binding.ActorReference == root &&
            WorkflowTestScope.ContextEquals(stored.Scope, new(test.ScopeId, test.ExpiresAt, test.Tenant, new(test.Partition)));
    }
}
