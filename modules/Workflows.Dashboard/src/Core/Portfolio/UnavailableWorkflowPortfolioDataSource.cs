using Elsa.Workflows.Design.Persistence.Core.Entities;

namespace Elsa.Workflows.Dashboard.Core.Portfolio;

internal sealed class UnavailableWorkflowPortfolioDataSource : IWorkflowPortfolioDataSource
{
    public bool IsAvailable => false;

    public Task<WorkflowPortfolioBaseCounts> QueryBaseCountsAsync(
        string tenantId,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Unavailable portfolio provider cannot execute queries.");

    public IAsyncEnumerable<WorkflowDefinitionDraft> StreamCurrentDraftsAsync(
        string tenantId,
        CancellationToken cancellationToken = default) =>
        AsyncEnumerable.Empty<WorkflowDefinitionDraft>();
}
