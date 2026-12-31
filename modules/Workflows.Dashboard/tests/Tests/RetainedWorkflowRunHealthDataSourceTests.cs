using Elsa.Workflows.Dashboard.Core.RunHealth;
using Elsa.Workflows.Dashboard.Core;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Inspection.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Dashboard.Tests;

public sealed class RetainedWorkflowRunHealthDataSourceTests
{
    private const string Tenant = "tenant-a";
    private static readonly DateTimeOffset From = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Counts_each_outcome_in_the_bucket_the_run_started_in()
    {
        var result = await QueryAsync([
            Run("completed", WorkflowExecutionStatus.Completed, From),
            Run("faulted", WorkflowExecutionStatus.Faulted, From.AddMinutes(59)),
            Run("cancelled", WorkflowExecutionStatus.Cancelled, From.AddHours(1)),
            Run("suspended", WorkflowExecutionStatus.Suspended, From.AddHours(1)),
            Run("running", WorkflowExecutionStatus.Running, From.AddHours(1))
        ]);

        Assert.Equal((5, 1, 1, 1, 2, 1), (result.StartedCount, result.SucceededCount, result.FailedCount,
            result.CancelledCount, result.IncompleteCount, result.RunningCount));
        Assert.Equal([2, 3], result.Buckets.Select(bucket => bucket.StartedCount));
        Assert.Equal([1, 0], result.Buckets.Select(bucket => bucket.FailedCount));
    }

    [Fact]
    public async Task Counts_starts_inside_the_window_and_running_runs_of_any_start()
    {
        var result = await QueryAsync([
            Run("before", WorkflowExecutionStatus.Running, From.AddTicks(-1)),
            Run("at-the-end", WorkflowExecutionStatus.Completed, From.AddHours(2)),
            Run("unknown-start", WorkflowExecutionStatus.Running, null),
            Run("inside", WorkflowExecutionStatus.Completed, From.AddHours(2).AddTicks(-1))
        ]);

        Assert.Equal((1, 2), (result.StartedCount, result.RunningCount));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Counts_test_runs_only_when_asked(bool includeTestRuns, int expected)
    {
        var result = await QueryAsync([
            Run("published", WorkflowExecutionStatus.Running, From),
            Run("test", WorkflowExecutionStatus.Running, From) with { RunKind = WorkflowRunKind.TestRun }
        ], includeTestRuns: includeTestRuns);

        Assert.Equal((expected, expected), (result.StartedCount, result.RunningCount));
    }

    [Fact]
    public async Task Leaves_out_runs_the_caller_may_not_inspect_and_rows_the_source_cannot_read()
    {
        var result = await QueryAsync([
            Run("readable", WorkflowExecutionStatus.Faulted, From),
            Run("hidden", WorkflowExecutionStatus.Faulted, From),
            Run("other-tenant", WorkflowExecutionStatus.Running, From) with { TenantId = "tenant-b" },
            null
        ], hidden: "hidden");

        Assert.Equal((1, 1, 0), (result.StartedCount, result.FailedCount, result.RunningCount));
        Assert.Equal(1, Assert.Single(result.HighestFailureDefinitions).FailedCount);
    }

    [Fact]
    public async Task Says_so_when_the_caller_may_inspect_none_of_the_runs()
    {
        var refused = await new WorkflowRunHealthService(Source([Run("hidden", WorkflowExecutionStatus.Faulted, From)], "hidden")).QueryAsync(Query());
        var empty = await new WorkflowRunHealthService(Source([])).QueryAsync(Query());

        Assert.Equal((WorkflowRunHealthStatus.Unavailable, WorkflowRunHealthSnapshot.RunsNotPermitted), (refused.Status, refused.ErrorCode));
        Assert.Equal(WorkflowRunHealthStatus.Ready, empty.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_health_requires_both_retained_runs_and_inspection_access(bool useShell)
    {
        var services = new ServiceCollection();
        if (useShell)
            new WorkflowsDashboardRetainedFeature().ConfigureServices(services);
        else
            services.AddWorkflowDashboard();

        await AssertAvailabilityAsync(false);
        services.AddScoped<IWorkflowRetainedRunSource>(_ => new Runs([Run("visible", WorkflowExecutionStatus.Faulted, From)]));
        await AssertAvailabilityAsync(false);
        services.AddScoped<IActivityInspectionContextAsync>(_ => new Inspection(null));
        await AssertAvailabilityAsync(true);

        async Task AssertAvailabilityAsync(bool expected)
        {
            await using var provider = services.BuildServiceProvider(validateScopes: true);
            await using var scope = provider.CreateAsyncScope();
            var reader = Assert.Single(scope.ServiceProvider.GetServices<IWorkflowRunHealthDataSource>());
            Assert.Equal(expected, reader.IsAvailable);
            var service = scope.ServiceProvider.GetRequiredService<IWorkflowRunHealthService>();
            var snapshot = await service.QueryAsync(Query());
            Assert.Equal(expected ? WorkflowRunHealthStatus.Ready : WorkflowRunHealthStatus.Unavailable, snapshot.Status);
            Assert.Equal(expected ? 1 : 0, snapshot.FailedCount);
        }
    }

    [Fact]
    public async Task Ranks_the_five_definitions_with_the_most_failures()
    {
        var runs = Enumerable.Range(1, 6).SelectMany(definition => Enumerable.Range(0, definition)
            .Select(run => Run($"{definition}-{run}", WorkflowExecutionStatus.Faulted, From, $"definition-{definition}")));

        var result = await QueryAsync(runs);

        Assert.Equal([("definition-6", 6), ("definition-5", 5), ("definition-4", 4), ("definition-3", 3), ("definition-2", 2)],
            result.HighestFailureDefinitions.Select(definition => (definition.DefinitionId, definition.FailedCount)));
    }

    [Fact]
    public async Task Leaves_the_incident_counts_unknown()
    {
        var source = Source([Run("faulted", WorkflowExecutionStatus.Faulted, From)]);

        var snapshot = await new WorkflowRunHealthService(source).QueryAsync(Query());

        Assert.Equal(WorkflowRunHealthStatus.Ready, snapshot.Status);
        Assert.Equal(100m, snapshot.FailurePercentage);
        Assert.Null(snapshot.IncidentCount);
        Assert.Null(snapshot.IncidentBearingRunCount);
        Assert.Null(snapshot.IncidentBearingPercentage);
        Assert.All(snapshot.Buckets, bucket => Assert.Null(bucket.IncidentCount));
    }

    [Fact]
    public async Task Refuses_a_tenant_with_more_runs_than_one_query_may_read()
    {
        var runs = Enumerable.Repeat<WorkflowExecutionState?>(null, 100_001);

        await Assert.ThrowsAsync<WorkflowDashboardQueryException>(async () => await QueryAsync(runs));
    }

    private static async Task<WorkflowRunHealthAggregate> QueryAsync(IEnumerable<WorkflowExecutionState?> runs,
        bool includeTestRuns = false, string? hidden = null) =>
        Assert.IsType<WorkflowRunHealthAggregate>(await Source(runs, hidden).QueryAsync(new(Query(includeTestRuns),
            [new(0, From, From.AddHours(1)), new(1, From.AddHours(1), From.AddHours(2))])));

    private static WorkflowRunHealthQuery Query(bool includeTestRuns = false) =>
        new(From, From.AddHours(2), "Etc/UTC", WorkflowRunHealthBucketSize.Hour, Tenant, includeTestRuns);

    private static RetainedWorkflowRunHealthDataSource Source(IEnumerable<WorkflowExecutionState?> runs, string? hidden = null) =>
        new(new Runs(runs), new Inspection(hidden));

    private static WorkflowExecutionState Run(string id, WorkflowExecutionStatus status, DateTimeOffset? startedAt,
        string definition = "definition") =>
        new(id, new WorkflowExecutableIdentity("artifact", definition, "", "", ""), status, null, startedAt ?? From, startedAt, null, null,
            CorrelationId: null, ParentWorkflowExecutionId: null, TenantId: Tenant,
            SystemMetadata: new Dictionary<string, string>())
        {
            RunKind = WorkflowRunKind.PublishedRun
        };

    private sealed class Runs(IEnumerable<WorkflowExecutionState?> runs) : IWorkflowRetainedRunSource
    {
        public async IAsyncEnumerable<WorkflowExecutionState?> ReadAsync(string tenant,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Assert.Equal(Tenant, tenant);
            await Task.CompletedTask;
            foreach (var run in runs)
                yield return run;
        }
    }

    private sealed class Inspection(string? hidden) : IActivityInspectionContextAsync
    {
        public string TenantScope => "tenant:" + Tenant;
        public string AuditSubject => "operator";
        public string RequestCorrelationId => "request";

        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult("profile");

        public ValueTask<bool> CanInspectStructureAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(workflowExecution.WorkflowExecutionId != hidden);

        public ValueTask<bool> CanInspectSensitiveValuesAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);

        public ValueTask<bool> CanResolveSensitiveValuePayloadsAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);
    }
}
