using Elsa.Workflows.Design.Persistence.Core.Entities;

namespace Elsa.Workflows.Dashboard.Retained;

internal sealed class UnavailableWorkflowPortfolioDataSource : IWorkflowPortfolioDataSource
{
    public bool IsAvailable => false;
    public ValueTask<WorkflowPortfolioBaseCounts> QueryBaseCountsAsync(string tenantId, DateTimeOffset asOf, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Unavailable portfolio provider cannot execute queries.");
    public async IAsyncEnumerable<WorkflowDefinitionDraft> StreamCurrentDraftsAsync(
        string tenantId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield break;
    }
}
