using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Attention.Core;

internal sealed class AttentionAggregationService(
    AttentionContributorCatalog catalog,
    IPermissionAuthorizationService permissions,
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
        var results = await Task.WhenAll(contributors.Select(contributor =>
            EvaluateAsync(contributor, query.Context, explicitlySelected, cancellationToken)));

        return new AttentionAggregationResult(timeProvider.GetUtcNow(), results.OfType<AttentionContributorResult>().ToArray());
    }

    private async Task<AttentionContributorResult?> EvaluateAsync(
        IAttentionContributor contributor,
        AttentionQueryContext query,
        bool explicitlySelected,
        CancellationToken cancellationToken)
    {
        var descriptor = contributor.Descriptor;
        if (!await IsAuthorizedAsync(descriptor, query, cancellationToken))
            return explicitlySelected ? Failure(descriptor, AttentionContributorStatus.Forbidden, "CONTRIBUTOR_FORBIDDEN") : null;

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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (evaluation.IsCancellationRequested)
        {
            return Failure(descriptor, AttentionContributorStatus.TimedOut, "CONTRIBUTOR_TIMEOUT");
        }
        catch (TimeoutException)
        {
            evaluation.Cancel();
            return Failure(descriptor, AttentionContributorStatus.TimedOut, "CONTRIBUTOR_TIMEOUT");
        }
        catch (AttentionBudgetExceededException)
        {
            return Failure(descriptor, AttentionContributorStatus.Failed, "CONTRIBUTOR_BUDGET_EXCEEDED");
        }
        catch (Exception exception) when (!IsCriticalException(exception))
        {
            // The caller only learns that it failed, so this is the one place that has the cause.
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

    private async Task<bool> IsAuthorizedAsync(
        AttentionContributorDescriptor descriptor,
        AttentionQueryContext query,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(descriptor.RequiredPermission))
            return true;

        var decision = await permissions.AuthorizeAsync(
            new PermissionEvaluationContext(query.Principal, descriptor.RequiredPermission, query.TenantId),
            cancellationToken);
        return decision.Succeeded;
    }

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
