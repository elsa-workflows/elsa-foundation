using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Attention.Core;

internal sealed class AttentionAggregationService(
    AttentionContributorCatalog catalog,
    IAttentionPermissionEvaluator permissions,
    IOptions<AttentionOptions> options,
    TimeProvider timeProvider,
    ILogger<AttentionAggregationService> logger) : IAttentionAggregationService
{
    private readonly AttentionOptions _options = options.Value;

    public async Task<AttentionAggregationResult> AggregateAsync(
        AttentionQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var explicitlySelected = query.ContributorIds is { Count: > 0 };
        var contributors = explicitlySelected ? catalog.Select(query.ContributorIds!) : catalog.All;

        // Permission rules can share a scoped database context, so they run one after another.
        var evaluations = new List<Func<Task<AttentionContributorResult>>>();
        foreach (var contributor in contributors)
        {
            if (await permissions.IsAllowedAsync(contributor.Descriptor.RequiredPermission, query.Context, cancellationToken))
                evaluations.Add(() => EvaluateAsync(contributor, query.Context, cancellationToken));
            else if (explicitlySelected)
                evaluations.Add(() => Task.FromResult(Failure(contributor.Descriptor, AttentionContributorStatus.Forbidden, "CONTRIBUTOR_FORBIDDEN")));
        }

        var results = await Task.WhenAll(evaluations.Select(evaluate => evaluate()));
        return new AttentionAggregationResult(timeProvider.GetUtcNow(), results);
    }

    private async Task<AttentionContributorResult> EvaluateAsync(
        IAttentionContributor contributor,
        AttentionQueryContext query,
        CancellationToken cancellationToken)
    {
        var descriptor = contributor.Descriptor;
        using var evaluation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        evaluation.CancelAfter(_options.ContributorTimeout);

        try
        {
            var context = new AttentionContributorContext(
                query,
                new AttentionExecutionBudget(_options.MaxDownstreamCallsPerContributor),
                ResolveThresholds(descriptor));
            // A contributor can ignore its token, so the wait has the same limit.
            var contribution = await contributor.EvaluateAsync(context, evaluation.Token)
                .WaitAsync(_options.ContributorTimeout, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            return Normalize(descriptor, contribution);
        }
        // The caller only gets a status and a code, so the log is the one place that has the cause.
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is TimeoutException
            || exception is OperationCanceledException && evaluation.IsCancellationRequested)
        {
            evaluation.Cancel();
            logger.LogWarning(exception, "Attention contributor {ContributorId} timed out", descriptor.Id);
            return Failure(descriptor, AttentionContributorStatus.TimedOut, "CONTRIBUTOR_TIMEOUT");
        }
        catch (AttentionBudgetExceededException exception)
        {
            logger.LogWarning(exception, "Attention contributor {ContributorId} exceeded its call budget", descriptor.Id);
            return Failure(descriptor, AttentionContributorStatus.Failed, "CONTRIBUTOR_BUDGET_EXCEEDED");
        }
        catch (Exception exception) when (!IsCriticalException(exception))
        {
            logger.LogError(exception, "Attention contributor {ContributorId} failed", descriptor.Id);
            return Failure(descriptor, AttentionContributorStatus.Failed, "CONTRIBUTOR_FAILED");
        }
    }

    private static bool IsCriticalException(Exception exception) =>
        exception is OutOfMemoryException
            or StackOverflowException
            or AccessViolationException
            or AppDomainUnloadedException
            or BadImageFormatException
            or CannotUnloadAppDomainException
            or InvalidProgramException;

    private AttentionContributorResult Normalize(
        AttentionContributorDescriptor descriptor,
        AttentionContribution contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);
        if (contribution.Status == AttentionContributionStatus.Unavailable)
            return Failure(
                descriptor,
                AttentionContributorStatus.Unavailable,
                contribution.ErrorCode ?? "CONTRIBUTOR_UNAVAILABLE",
                contribution.Detail,
                contribution.DiagnosticDestination);

        foreach (var item in contribution.Items)
            AttentionItemValidator.Validate(item);

        if (contribution.TotalCount < contribution.Items.Count)
            throw new ArgumentException("Attention contribution total cannot be smaller than its returned item count.");

        var items = contribution.Items
            .Take(_options.MaxItemsPerContributor)
            .Select(ApplySensitivityPolicy)
            .ToArray();
        var totalCount = contribution.TotalCount;
        return new AttentionContributorResult(
            descriptor.Id,
            descriptor.DisplayName,
            AttentionContributorStatus.Ready,
            timeProvider.GetUtcNow(),
            totalCount,
            contribution.IsTruncated || totalCount > items.Length,
            items);
    }

    private AttentionItem ApplySensitivityPolicy(AttentionItem item) =>
        item.Sensitivity == AttentionSensitivity.Restricted && !_options.ExposeRestrictedSummaries
            ? item with { Summary = null }
            : item;

    private IReadOnlyDictionary<string, string> ResolveThresholds(AttentionContributorDescriptor descriptor)
    {
        var values = (descriptor.Thresholds ?? [])
            .ToDictionary(x => x.Key, x => x.DefaultValue, StringComparer.OrdinalIgnoreCase);
        if (!_options.ContributorThresholdOverrides.TryGetValue(descriptor.Id, out var overrides))
            return values;

        foreach (var (key, value) in overrides)
        {
            if (!values.ContainsKey(key))
                throw new InvalidOperationException($"Unknown threshold '{key}' for attention contributor '{descriptor.Id}'.");
            values[key] = value;
        }

        return values;
    }

    private AttentionContributorResult Failure(
        AttentionContributorDescriptor descriptor,
        AttentionContributorStatus status,
        string errorCode,
        string? detail = null,
        AttentionDestination? destination = null) =>
        new(
            descriptor.Id,
            descriptor.DisplayName,
            status,
            timeProvider.GetUtcNow(),
            0,
            false,
            [],
            errorCode,
            detail,
            destination);
}
