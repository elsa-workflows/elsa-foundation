using Elsa.Events.Core.Contracts;
using Elsa.Workflows.Dashboard.Core;
using Elsa.Workflows.Dashboard.Core.Portfolio;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Design.Validations.Core.Events;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Elsa.Workflows.Dashboard.Tests;

public sealed class WorkflowPortfolioServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 13, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_portfolio_is_unavailable_without_a_reader_or_validation_services()
    {
        var services = new ServiceCollection().AddWorkflowDashboard();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var portfolio = scope.ServiceProvider.GetRequiredService<IWorkflowPortfolioService>();

        var result = await portfolio.QueryAsync("tenant-a");

        Assert.Equal(WorkflowPortfolioStatus.Unavailable, result.Status);
        Assert.Equal("WORKFLOW_PORTFOLIO_PROVIDER_UNAVAILABLE", result.ErrorCode);
    }

    [Fact]
    public async Task An_available_reader_requires_draft_validation()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWorkflowPortfolioDataSource>(new InMemoryWorkflowPortfolioDataSource([], [], []));
        services.AddWorkflowDashboard();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var portfolio = scope.ServiceProvider.GetRequiredService<IWorkflowPortfolioService>();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => portfolio.QueryAsync("tenant-a"));

        Assert.Contains(nameof(IInlineEventPublisher), error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_selected_reader_counts_publications_until_they_expire_on_the_host_clock(bool useShell)
    {
        var clock = new FakeTimeProvider(Now);
        var expiresAt = Now.AddMinutes(1);
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IInlineEventPublisher>(new ValidationPublisher(new HashSet<string>(StringComparer.Ordinal)));
        services.AddSingleton<IReadOnlyCollection<WorkflowDefinition>>([Definition(0)]);
        services.AddSingleton<IReadOnlyCollection<WorkflowDefinitionDraft>>([]);
        services.AddSingleton<IReadOnlyCollection<WorkflowExecutableSourceReference>>([Reference(0) with { ExpiresAt = expiresAt }]);
        services.UseWorkflowPortfolioDataSource<InMemoryWorkflowPortfolioDataSource>();
        if (useShell)
            new WorkflowsDashboardRetainedFeature().ConfigureServices(services);
        else
            services.AddWorkflowDashboard();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var reader = Assert.Single(scope.ServiceProvider.GetServices<IWorkflowPortfolioDataSource>());
        Assert.IsType<InMemoryWorkflowPortfolioDataSource>(reader);
        var portfolio = scope.ServiceProvider.GetRequiredService<IWorkflowPortfolioService>();

        var before = await portfolio.QueryAsync("tenant-a");
        clock.Advance(expiresAt - Now);
        var atExpiry = await portfolio.QueryAsync("tenant-a");

        Assert.Equal(Now, before.GeneratedAt);
        Assert.Equal(1, before.PublishedDefinitionCount);
        Assert.Equal(expiresAt, atExpiry.GeneratedAt);
        Assert.Equal(0, atExpiry.PublishedDefinitionCount);
    }

    [Fact]
    public async Task The_portfolio_counts_all_pages_and_excludes_deleted_definitions_and_other_tenants()
    {
        var definitions = Enumerable.Range(0, 125).Select(index => Definition(index)).Concat([
            Definition(125, deleted: true),
            Definition(126, "tenant-b")
        ]).ToArray();
        var drafts = Enumerable.Range(0, 30).Select(index => Draft($"draft-{index}", $"definition-{index}", Now))
            .Concat([
                Draft("older", "definition-0", Now.AddMinutes(-1)),
                Draft("deleted-draft", "definition-125", Now),
                Draft("other-draft", "definition-126", Now, "tenant-b")
            ]).ToArray();
        var references = Enumerable.Range(0, 50).Select(index => Reference(index)).ToArray();
        var publisher = new ValidationPublisher(new HashSet<string>(["draft-0", "draft-1", "draft-2"], StringComparer.Ordinal));
        var service = new WorkflowPortfolioService(
            new InMemoryWorkflowPortfolioDataSource(definitions, drafts, references),
            publisher,
            new WorkflowPortfolioOptions { MaximumConcurrentValidations = 4 },
            new FakeTimeProvider(Now));

        var result = await service.QueryAsync("tenant-a");

        Assert.Equal(125, result.ActiveDefinitionCount);
        Assert.Equal(50, result.PublishedDefinitionCount);
        Assert.Equal(30, result.UnpublishedDraftCount);
        Assert.Equal(3, result.InvalidDraftCount);
        Assert.True(publisher.MaximumConcurrency <= 4);
        Assert.Equal(30, publisher.ValidatedCount);
    }

    [Fact]
    public async Task A_tenant_is_required_before_reading_the_portfolio()
    {
        var service = new WorkflowPortfolioService(
            new InMemoryWorkflowPortfolioDataSource([], [], []),
            new ValidationPublisher(new HashSet<string>(StringComparer.Ordinal)),
            new WorkflowPortfolioOptions(),
            new FakeTimeProvider(Now));

        await Assert.ThrowsAsync<WorkflowDashboardQueryException>(async () => await service.QueryAsync(""));
    }

    private static WorkflowDefinition Definition(int index, string tenant = "tenant-a", bool deleted = false) => new()
    {
        Id = $"definition-{index}",
        TenantId = tenant,
        Name = $"Definition {index}",
        CreatedAt = Now,
        LastModifiedAt = Now,
        DeletedAt = deleted ? Now : null
    };

    private static WorkflowDefinitionDraft Draft(string id, string definitionId, DateTimeOffset modified, string tenant = "tenant-a") => new()
    {
        Id = id,
        WorkflowDefinitionId = definitionId,
        TenantId = tenant,
        State = WorkflowDefinitionState.Empty,
        CreatedAt = modified,
        LastModifiedAt = modified
    };

    private static WorkflowExecutableSourceReference Reference(int index) => new(
        $"reference-{index}", $"artifact-{index}", "WorkflowDefinitionVersion", $"version-{index}", "1",
        $"definition-{index}", $"version-{index}", "1", Now, Now,
        WorkflowExecutableReferenceScope.Published);

    private sealed class ValidationPublisher(IReadOnlySet<string> invalidIds) : IInlineEventPublisher
    {
        private int _active;
        private int _maximum;
        private int _validated;
        public int MaximumConcurrency => _maximum;
        public int ValidatedCount => _validated;

        public async Task Publish(IEvent @event, CancellationToken cancellationToken = default)
        {
            var active = Interlocked.Increment(ref _active);
            InterlockedExtensions.Max(ref _maximum, active);
            try
            {
                await Task.Delay(2, cancellationToken);
                var validating = Assert.IsType<DraftValidating>(@event);
                if (invalidIds.Contains(validating.Draft.Id))
                    validating.Errors.Add(new ValidationError("$workflow", "Test", "Invalid"));
                Interlocked.Increment(ref _validated);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }

    private static class InterlockedExtensions
    {
        public static void Max(ref int target, int value)
        {
            var current = Volatile.Read(ref target);
            while (value > current)
            {
                var previous = Interlocked.CompareExchange(ref target, value, current);
                if (previous == current) return;
                current = previous;
            }
        }
    }
}
