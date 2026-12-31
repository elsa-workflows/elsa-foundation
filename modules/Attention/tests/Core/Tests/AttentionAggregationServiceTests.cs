using System.Security.Claims;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Elsa.Attention.Core.Tests;

public sealed class AttentionAggregationServiceTests
{
    [Fact]
    public async Task Unfiltered_discovery_omits_forbidden_contributors_but_explicit_selection_reports_forbidden()
    {
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("public.source", requiredPermission: "attention.test:read"),
            new StubContributor("private.source", requiredPermission: "private:read")
        ]);
        var service = CreateService(catalog);
        var context = new AttentionQueryContext(new ClaimsPrincipal(), "tenant-1");

        var discovered = await service.AggregateAsync(new AttentionQuery(context));
        var explicitlySelected = await service.AggregateAsync(new AttentionQuery(context, ["private.source"]));

        Assert.Equal(["public.source"], discovered.Contributors.Select(x => x.ContributorId));
        var forbidden = Assert.Single(explicitlySelected.Contributors);
        Assert.Equal(AttentionContributorStatus.Forbidden, forbidden.Status);
        Assert.Empty(forbidden.Items);
    }

    [Fact]
    public async Task Contributor_failures_are_isolated_and_successful_items_are_bounded()
    {
        var items = Enumerable.Range(1, 7).Select(x => Item($"item-{x}")).ToArray();
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("healthy.source", (_, _) => Task.FromResult(AttentionContribution.Ready(items))),
            new StubContributor("broken.source", (_, _) => throw new InvalidOperationException("sensitive failure"))
        ]);
        var service = CreateService(catalog);

        var result = await service.AggregateAsync(Query());

        var healthy = Assert.Single(result.Contributors, x => x.ContributorId == "healthy.source");
        Assert.Equal(AttentionContributorStatus.Ready, healthy.Status);
        Assert.Equal(5, healthy.Items.Count);
        Assert.Equal(7, healthy.TotalCount);
        Assert.True(healthy.IsTruncated);
        var failed = Assert.Single(result.Contributors, x => x.ContributorId == "broken.source");
        Assert.Equal(AttentionContributorStatus.Failed, failed.Status);
        Assert.Equal("CONTRIBUTOR_FAILED", failed.ErrorCode);
        Assert.DoesNotContain("sensitive", failed.Detail ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Critical_contributor_failures_are_not_hidden_as_safe_failures()
    {
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("critical.source", (_, _) => throw new OutOfMemoryException("critical failure"))
        ]);
        var service = CreateService(catalog);

        await Assert.ThrowsAsync<OutOfMemoryException>(() => service.AggregateAsync(Query()));
    }

    [Fact]
    public async Task Slow_contributor_times_out_without_blocking_a_ready_contributor()
    {
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("slow.source", async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return AttentionContribution.Ready([]);
            }),
            new StubContributor("ready.source", (_, _) => Task.FromResult(AttentionContribution.Ready([Item("ready")])))
        ]);
        var service = CreateService(catalog, new AttentionOptions { ContributorTimeout = TimeSpan.FromMilliseconds(20) });

        var result = await service.AggregateAsync(Query());

        Assert.Equal(AttentionContributorStatus.TimedOut, Assert.Single(result.Contributors, x => x.ContributorId == "slow.source").Status);
        Assert.Equal(AttentionContributorStatus.Ready, Assert.Single(result.Contributors, x => x.ContributorId == "ready.source").Status);
    }

    [Fact]
    public async Task Caller_cancellation_cancels_the_whole_aggregation()
    {
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("slow.source", async (_, cancellationToken) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return AttentionContribution.Ready([]);
            })
        ]);
        var service = CreateService(catalog);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.AggregateAsync(Query(), cancellation.Token));
    }

    [Fact]
    public async Task Exceeding_the_downstream_call_budget_returns_a_safe_failure()
    {
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("busy.source", (context, _) =>
            {
                context.Budget.ConsumeDownstreamCall();
                context.Budget.ConsumeDownstreamCall();
                context.Budget.ConsumeDownstreamCall();
                return Task.FromResult(AttentionContribution.Ready([]));
            })
        ]);
        var service = CreateService(catalog);

        var result = await service.AggregateAsync(Query());

        var failed = Assert.Single(result.Contributors);
        Assert.Equal(AttentionContributorStatus.Failed, failed.Status);
        Assert.Equal("CONTRIBUTOR_BUDGET_EXCEEDED", failed.ErrorCode);
    }

    [Fact]
    public async Task A_contributor_that_cancels_itself_fails_alone_and_its_cause_is_logged()
    {
        var cause = new OperationCanceledException("a request inside the contributor was cancelled");
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("cancelled.source", (_, _) => throw cause),
            new StubContributor("healthy.source", requiredPermission: "attention.test:read")
        ]);
        var logger = new CapturingLogger();

        var result = await CreateService(catalog, logger: logger).AggregateAsync(Query());

        Assert.Equal(
            [("cancelled.source", AttentionContributorStatus.Failed), ("healthy.source", AttentionContributorStatus.Ready)],
            result.Contributors.Select(x => (x.ContributorId, x.Status)));
        var entry = Assert.Single(logger.Entries);
        Assert.Same(cause, entry.Exception);
        Assert.Contains("cancelled.source", entry.Message);
    }

    [Fact]
    public async Task A_contributor_that_ignores_cancellation_still_times_out()
    {
        var never = new TaskCompletionSource<AttentionContribution>();
        var logger = new CapturingLogger();
        var service = CreateService(
            new AttentionContributorCatalog([new StubContributor("stuck.source", (_, _) => never.Task)]),
            new AttentionOptions { ContributorTimeout = TimeSpan.FromMilliseconds(20) },
            logger);

        var result = await service.AggregateAsync(Query());

        Assert.Equal(AttentionContributorStatus.TimedOut, Assert.Single(result.Contributors).Status);
        Assert.Contains("stuck.source", Assert.Single(logger.Entries).Message);
    }

    [Fact]
    public async Task Permissions_are_checked_one_after_another()
    {
        var permissions = new OverlapDetectingPermissions();
        var catalog = new AttentionContributorCatalog(
            [new StubContributor("one", "one:read"), new StubContributor("two", "two:read"), new StubContributor("three", "three:read")]);

        var result = await CreateService(catalog, permissions: permissions).AggregateAsync(Query());

        Assert.Equal(["one", "three", "two"], result.Contributors.Select(x => x.ContributorId));
    }

    [Theory]
    [InlineData("", "Contributor IDs cannot be empty.")]
    [InlineData("missing.source", "Unknown attention contributor: missing.source.")]
    public async Task A_query_for_an_empty_or_unknown_contributor_is_refused(string contributorId, string message)
    {
        var service = CreateService(new AttentionContributorCatalog([new StubContributor("source", requiredPermission: "attention.test:read")]));

        var error = await Assert.ThrowsAsync<AttentionQueryException>(() =>
            service.AggregateAsync(Query() with { ContributorIds = ["source", contributorId] }));

        Assert.Equal(message, error.Message);
    }

    [Fact]
    public async Task Invalid_item_contract_fails_only_its_contributor()
    {
        var invalid = Item("invalid") with { Destination = new AttentionDestination("https://outside.example", "Leave") };
        var catalog = new AttentionContributorCatalog(
        [
            new StubContributor("invalid.source", (_, _) => Task.FromResult(AttentionContribution.Ready([invalid]))),
            new StubContributor("valid.source", (_, _) => Task.FromResult(AttentionContribution.Ready([Item("valid")])))
        ]);
        var service = CreateService(catalog);

        var result = await service.AggregateAsync(Query());

        Assert.Equal(AttentionContributorStatus.Failed, Assert.Single(result.Contributors, x => x.ContributorId == "invalid.source").Status);
        Assert.Equal(AttentionContributorStatus.Ready, Assert.Single(result.Contributors, x => x.ContributorId == "valid.source").Status);
    }

    [Fact]
    public async Task Host_threshold_overrides_are_passed_to_contributors_and_restricted_summaries_are_suppressed_by_default()
    {
        string? horizon = null;
        var contributor = new StubContributor("secrets", (context, _) =>
        {
            horizon = context.Thresholds["expiryHorizon"];
            return Task.FromResult(AttentionContribution.Ready(
            [
                Item("expiring") with
                {
                    Summary = "restricted detail",
                    Sensitivity = AttentionSensitivity.Restricted
                }
            ]));
        }, thresholds:
        [
            new AttentionThresholdDescriptor("expiryHorizon", "Expiry horizon", "Days before expiry.", "30")
        ]);
        var catalog = new AttentionContributorCatalog([contributor]);
        var options = new AttentionOptions
        {
            ContributorThresholdOverrides = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["secrets"] = new(StringComparer.OrdinalIgnoreCase) { ["expiryHorizon"] = "7" }
            }
        };

        var result = await CreateService(catalog, options).AggregateAsync(Query());

        Assert.Equal("7", horizon);
        Assert.Null(Assert.Single(Assert.Single(result.Contributors).Items).Summary);
    }

    private static AttentionAggregationService CreateService(
        AttentionContributorCatalog catalog,
        AttentionOptions? options = null,
        ILogger<AttentionAggregationService>? logger = null,
        IAttentionPermissionEvaluator? permissions = null) =>
        new(
            catalog,
            permissions ?? new Permissions("attention.test:read"),
            Options.Create(options ?? new AttentionOptions()),
            TimeProvider.System,
            logger ?? NullLogger<AttentionAggregationService>.Instance);

    private static AttentionQuery Query() =>
        new(new AttentionQueryContext(new ClaimsPrincipal(), "tenant-1"));

    private static AttentionItem Item(string id)
    {
        var now = new DateTimeOffset(2026, 7, 13, 10, 0, 0, TimeSpan.Zero);
        return new(
            id,
            "1",
            AttentionSeverity.Warning,
            $"Attention {id}",
            null,
            now,
            now,
            1,
            new AttentionDestination($"/attention/{id}", "Inspect"),
            [],
            AttentionSensitivity.Metadata);
    }

    private sealed class StubContributor : IAttentionContributor
    {
        private readonly Func<AttentionContributorContext, CancellationToken, Task<AttentionContribution>> _evaluate;

        public StubContributor(string id, string requiredPermission) : this(
            id,
            (_, _) => Task.FromResult(AttentionContribution.Ready([])),
            requiredPermission)
        {
        }

        public StubContributor(
            string id,
            Func<AttentionContributorContext, CancellationToken, Task<AttentionContribution>> evaluate,
            string requiredPermission = "attention.test:read",
            IReadOnlyCollection<AttentionThresholdDescriptor>? thresholds = null)
        {
            Descriptor = new AttentionContributorDescriptor(id, id, requiredPermission, thresholds);
            _evaluate = evaluate;
        }

        public AttentionContributorDescriptor Descriptor { get; }

        public Task<AttentionContribution> EvaluateAsync(AttentionContributorContext context, CancellationToken cancellationToken = default) =>
            _evaluate(context, cancellationToken);
    }

    private sealed class Permissions(params string[] granted) : IAttentionPermissionEvaluator
    {
        public Task<bool> IsAllowedAsync(string permission, AttentionQueryContext caller, CancellationToken cancellationToken = default) =>
            Task.FromResult(granted.Contains(permission));
    }

    private sealed class OverlapDetectingPermissions : IAttentionPermissionEvaluator
    {
        private bool _busy;

        public async Task<bool> IsAllowedAsync(string permission, AttentionQueryContext caller, CancellationToken cancellationToken = default)
        {
            Assert.False(_busy);
            _busy = true;
            await Task.Yield();
            _busy = false;
            return true;
        }
    }

    private sealed class CapturingLogger : ILogger<AttentionAggregationService>
    {
        public List<(string Message, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((formatter(state, exception), exception));
    }
}
