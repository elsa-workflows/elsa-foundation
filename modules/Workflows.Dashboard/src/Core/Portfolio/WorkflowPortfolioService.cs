using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Design.Validations.Core;
using Elsa.Workflows.Design.Validations.Core.Models;

namespace Elsa.Workflows.Dashboard.Core.Portfolio;

internal sealed class WorkflowPortfolioService(
    IWorkflowPortfolioDataSource dataSource,
    IInlineEventPublisher? eventPublisher,
    WorkflowPortfolioOptions options,
    TimeProvider? timeProvider = null) : IWorkflowPortfolioService
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public async Task<WorkflowPortfolioSnapshot> QueryAsync(
        string tenantId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tenantId))
            throw new WorkflowDashboardQueryException("An authenticated tenant scope is required.");
        if (options.MaximumConcurrentValidations <= 0)
            throw new InvalidOperationException("Portfolio validation concurrency must be positive.");

        var generatedAt = _timeProvider.GetUtcNow();
        if (!dataSource.IsAvailable)
            return new(WorkflowPortfolioStatus.Unavailable, generatedAt, 0, 0, 0, 0, "WORKFLOW_PORTFOLIO_PROVIDER_UNAVAILABLE");

        var publisher = eventPublisher ?? throw new InvalidOperationException(
            $"Register {nameof(IInlineEventPublisher)} to validate workflow portfolio drafts.");
        var counts = await dataSource.QueryBaseCountsAsync(tenantId, generatedAt, cancellationToken).ConfigureAwait(false);
        var invalid = 0;
        await Parallel.ForEachAsync(
            dataSource.StreamCurrentDraftsAsync(tenantId, cancellationToken),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = options.MaximumConcurrentValidations,
                CancellationToken = cancellationToken
            },
            async (draft, validationCancellationToken) =>
            {
                var errors = await publisher.TryDeriveValidationErrorsAsync(draft, validationCancellationToken)
                    .ConfigureAwait(false);
                if (errors.Any(error => !string.Equals(error.Severity, ValidationSeverities.Warning, StringComparison.Ordinal)))
                    Interlocked.Increment(ref invalid);
            }).ConfigureAwait(false);

        return new(
            WorkflowPortfolioStatus.Ready,
            generatedAt,
            counts.ActiveDefinitionCount,
            counts.PublishedDefinitionCount,
            counts.UnpublishedDraftCount,
            invalid);
    }
}
