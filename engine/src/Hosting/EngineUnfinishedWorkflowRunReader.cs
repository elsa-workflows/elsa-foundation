using System.Runtime.CompilerServices;
using Elsa.Persistence.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Engine.Serving;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Hosting;

internal sealed class EngineUnfinishedWorkflowRunReader(EngineRuns runs, IPersistenceAccessContextAccessor access) : IUnfinishedWorkflowRunReader
{
    public async IAsyncEnumerable<UnfinishedWorkflowRun> ListAsync(string definitionId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // An empty answer would say that nothing runs, while this host only does not hold those runs.
        if (access.Current.Scope?.Value != runs.Tenant.Tenant)
            throw new InvalidOperationException($"This host holds the workflow runs of tenant '{runs.Tenant.Tenant}' only.");

        var query = new ActorQuery(Status: ActorStatus.Running, Labels: new Dictionary<string, string> { ["definition"] = definitionId });
        PageToken? next = null;
        do
        {
            var page = await runs.ReadPageAsync(query, next, cancellationToken);
            foreach (var item in page.Items)
                if (item is { Run: var run })
                    yield return new(run.Workflow, run.PublishedStart?.DefinitionVersionId);
            next = page.Next;
        } while (next is not null);
    }
}
