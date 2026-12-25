using System.Data.Common;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Http;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost.ActivationStrategies;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.ActorFoundation.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Which runs an activation strategy lets start, on a whole host.</summary>
public sealed class WorkflowActivationStrategyTests
{
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);

    [Fact]
    public Task A_singleton_has_one_active_run_on_Sqlite() => CheckSingletonAsync(postgres: false);

    [SkippableFact]
    public Task A_singleton_has_one_active_run_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckSingletonAsync(postgres: true);
    }

    private static async Task CheckSingletonAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, WithActivationStrategy(Waiting("job"), "Singleton"), WithActivationStrategy(Waiting("other"), "Singleton"));

        var first = await host.StartAsync("job", key: "first");
        Assert.Equal("Accepted", first.CommandDispatchStatus);
        var second = await host.StartAsync("job");
        Assert.Equal(("Rejected", "AlreadyRunning", first.WorkflowExecutionId), (second.CommandDispatchStatus, second.Reason, second.ActiveWorkflowExecutionId));
        Assert.Equal("Accepted", (await host.StartAsync("other")).CommandDispatchStatus);
        Assert.Equal(0, await host.CountAsync("elsa_engine_prepared_start"));
        await AssertRepeatFindsFirstAsync();

        await host.EndAsync(first.WorkflowExecutionId!);

        Assert.Equal("Accepted", (await host.StartAsync("job")).CommandDispatchStatus);
        await AssertRepeatFindsFirstAsync();

        // A client that repeats its request asks for the run it started, whichever run is active.
        async Task AssertRepeatFindsFirstAsync()
        {
            var repeat = await host.StartAsync("job", key: "first");
            Assert.Equal(("Duplicate", first.WorkflowExecutionId), (repeat.CommandDispatchStatus, repeat.WorkflowExecutionId));
        }
    }

    [Fact]
    public Task Deleting_a_run_deletes_its_claim_on_Sqlite() => CheckDeletionAsync(postgres: false);

    [SkippableFact]
    public Task Deleting_a_run_deletes_its_claim_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckDeletionAsync(postgres: true);
    }

    private static async Task CheckDeletionAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, WithActivationStrategy(Waiting("job"), "Singleton"));
        await host.EndAsync((await host.StartAsync("job")).WorkflowExecutionId!);
        Assert.Equal(1, await host.CountAsync("elsa_engine_exclusive_start"));

        await host.DeleteFinishedRunsAsync();

        Assert.Equal(0, await host.CountAsync("elsa_engine_exclusive_start"));
        Assert.Equal("Accepted", (await host.StartAsync("job")).CommandDispatchStatus);
    }

    [Fact]
    public async Task A_run_that_faults_lets_the_next_one_start()
    {
        await using var host = await Host.StartAsync(false, WithActivationStrategy(
            ExecutableOf("job", "job", Node("fault", Types.Fault, [Literal("message", "no stock", "String")])), "Singleton"));

        var first = await host.StartAsync("job");
        await host.WaitForEndAsync(first.WorkflowExecutionId!);

        Assert.Equal("Accepted", (await host.StartAsync("job")).CommandDispatchStatus);
    }

    [Theory]
    [InlineData("CorrelatedSingleton", "Accepted")]
    [InlineData("Correlation", "Rejected")]
    public async Task A_correlation_id_limits_one_workflow_or_all_that_use_the_strategy(string strategy, string otherWorkflow)
    {
        await using var host = await Host.StartAsync(false, WithActivationStrategy(Waiting("job"), strategy), WithActivationStrategy(Waiting("other"), strategy));

        Assert.Equal("Accepted", (await host.StartAsync("job", correlationId: "A")).CommandDispatchStatus);

        Assert.Equal("Rejected", (await host.StartAsync("job", correlationId: "A")).CommandDispatchStatus);
        Assert.Equal("Accepted", (await host.StartAsync("job", correlationId: "B")).CommandDispatchStatus);
        Assert.Equal(otherWorkflow, (await host.StartAsync("other", correlationId: "A")).CommandDispatchStatus);
        var refused = await Assert.ThrowsAsync<WorkflowExecutableStartRejectedException>(() => host.StartAsync("job"));
        Assert.Equal((WorkflowExecutableStartRejectionCategory.Input, WorkflowActivationStrategies.CorrelationIdRequiredReason), (refused.Category, refused.ReasonCode));
    }

    [Fact]
    public Task An_HTTP_request_that_would_start_a_second_run_is_refused_on_Sqlite() => CheckRequestsAsync(postgres: false);

    [SkippableFact]
    public Task An_HTTP_request_that_would_start_a_second_run_is_refused_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckRequestsAsync(postgres: true);
    }

    private static async Task CheckRequestsAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, WithActivationStrategy(Requested(), "Singleton"));

        var first = await host.RequestAsync(withoutReply: true);
        Assert.Equal(EventReplyStatus.Accepted, first.Status);

        foreach (var withoutReply in new[] { true, false })
        {
            var second = await host.RequestAsync(withoutReply);
            Assert.Equal((EventReplyStatus.Refused, EventRefusal.AlreadyRunning, first.RunId), (second.Status, second.Refusal, second.RunId));
        }
        Assert.Equal(0, await host.CountAsync("elsa_engine_prepared_start"));
    }

    [Fact]
    public Task A_schedule_skips_the_times_at_which_a_run_is_active_on_Sqlite() => CheckScheduleAsync(postgres: false);

    [SkippableFact]
    public Task A_schedule_skips_the_times_at_which_a_run_is_active_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckScheduleAsync(postgres: true);
    }

    private static async Task CheckScheduleAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, WithActivationStrategy(ExecutableOf("job", "job", Sequence("sequence",
            Node("start", Types.Timer, [Literal("Interval", "PT1S", "String")]),
            Node("wait", Types.Event, [Literal("EventName", "Continue", "String")]))), "Singleton"));

        var occurrences = await host.WaitForOccurrencesAsync(rows => rows.Count(row => row.Skipped) >= 2);
        var first = Assert.Single(occurrences, row => row.Run is not null).Run!;
        Assert.True(await host.HasLiveExecutableAsync("job"));

        await host.EndAsync(first);

        // A skipped time is not made up for: the next run belongs to a later one.
        var skipped = occurrences.Where(row => row.Skipped).Select(row => row.Id).ToHashSet();
        occurrences = await host.WaitForOccurrencesAsync(rows => rows.Any(row => row.Run is not null && row.Run != first));
        Assert.All(occurrences.Where(row => skipped.Contains(row.Id)), row => Assert.True(row.Skipped));
    }

    [Fact]
    public async Task A_workflow_that_an_HTTP_request_starts_cannot_need_a_correlation_id()
    {
        await using var host = await Host.StartAsync(false);

        var refused = await host.PublishAsync(WithActivationStrategy(Requested(), "Correlation"));

        Assert.Contains("an HTTP request, which has no correlation id", refused.Diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_strategies_with_one_alias_are_refused() =>
        Assert.Contains("'Singleton'", Assert.Throws<InvalidOperationException>(() =>
            new WorkflowActivationStrategies([new SingletonStrategy(), new SingletonStrategy()])).Message, StringComparison.Ordinal);

    private static WorkflowExecutable Waiting(string id) =>
        ExecutableOf(id, id, Sequence("sequence", Node("wait", Types.Event, [Literal("EventName", "Continue", "String")])));

    private static WorkflowExecutable Requested() => ExecutableOf("job", "job", Sequence("sequence",
        Node("start", Types.HttpEndpoint, [Literal("Path", "job"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true, "Boolean")]),
        Node("wait", Types.Event, [Literal("EventName", "Continue", "String")])));

    private sealed class Host : IAsyncDisposable
    {
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(30));
        private readonly KernelTestStores _stores;
        private readonly ServiceProvider _services;
        private readonly KernelShellRuntime _shell;

        private Host(KernelTestStores stores)
        {
            _stores = stores;
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddLogging(builder => builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
            KernelRuntimeFixture.Add(services, stores.Provider, stores.Runtime);
            new WorkflowsRuntimeKernelHostingFeature
                { Provider = stores.Provider, SqlitePath = stores.FoundationPath, PostgresConnectionString = stores.Foundation }.ConfigureServices(services);
            new Elsa.Workflows.Runtime.Scheduling.WorkflowsRuntimeScheduleCalculationFeature().ConfigureServices(services);
            new Elsa.Activities.Scheduling.KernelActivitiesSchedulingFeature().ConfigureServices(services);
            var kernel = new WorkflowsRuntimeKernelFeature();
            kernel.ConfigureServices(services);
            new Elsa.Http.HttpFeature().ConfigureServices(services);
            new KernelActivitiesHttpFeature().ConfigureServices(services);
            RegisterFixtureActivities(services, projectPrototypeRequests: false);
            UseRegisteredHttpActivities(services);
            services.AddActivityKeys("event");
            services.AddSingleton<IWorkflowExecutableStartPolicy>(new AllowWorkflowExecutableStartPolicy());
            kernel.PostConfigureServices(services);
            _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            _shell = _services.GetRequiredService<KernelShellRuntime>();
        }

        private KernelRuns Runs => _services.GetRequiredService<KernelRuns>();

        private IWorkflowEvents Events => _services.GetRequiredService<IWorkflowEvents>();

        internal static async Task<Host> StartAsync(bool postgres, params WorkflowExecutable[] workflows)
        {
            var host = new Host(await KernelTestStores.CreateAsync(postgres, CancellationToken.None));
            await using (var scope = await host.OpenScopeAsync())
                await scope.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(host._deadline.Token);
            await host._shell.PreparePublicationsAsync(host._deadline.Token);
            foreach (var workflow in workflows)
            {
                var published = await host.PublishAsync(workflow);
                Assert.True(published.Succeeded, published.Diagnostic);
            }
            await new StartKernelShell(host._shell).InitializeAsync(host._deadline.Token);
            return host;
        }

        internal async Task<WorkflowActivationResult> PublishAsync(WorkflowExecutable workflow)
        {
            await using var scope = await OpenScopeAsync();
            var services = scope.ServiceProvider;
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(workflow, _deadline.Token);
            var (id, now) = (workflow.Identity, DateTimeOffset.UtcNow);
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            return await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                new(workflow, source, KernelServing.DefaultSlotName, "publish-" + id.DefinitionId, WorkflowActivationSource.Publishing, 0), _deadline.Token);
        }

        internal async Task<WorkflowExecutionStartDispatchView> StartAsync(string workflow, string? correlationId = null, string? key = null)
        {
            await using var scope = await OpenScopeAsync();
            return WorkflowExecutionStartDispatchView.From(await scope.ServiceProvider.GetRequiredService<KernelPublishedRunDispatcher>().DispatchAsync(
                new(workflow, "test", idempotencyKey: key, runKind: WorkflowRunKind.PublishedRun, correlationId: correlationId), cancellationToken: _deadline.Token));
        }

        internal Task<EventReply> RequestAsync(bool withoutReply)
        {
            var slot = Assert.Single(_services.GetRequiredService<KernelServing>().Slots);
            var index = _services.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Request);
            var trigger = Assert.Single(KernelActivationCoordinator.DescribeTriggers(slot.Workflow, index.ActivityTypes, slot: slot));
            return Events.RequestAsync(trigger.Start!.Key, JsonSerializer.SerializeToElement(new { method = "POST", path = "job" }),
                new RequestOptions(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddSeconds(10), ServedStart: trigger.ServedStart)
                    { StartWithoutReply = withoutReply }, _deadline.Token).AsTask();
        }

        /// <summary>Sends every waiting run on, and waits for the end of this one.</summary>
        internal async Task EndAsync(string run)
        {
            while (!await Runs.IsWaitingAsync(new(run), _deadline.Token)) await Task.Delay(20, _deadline.Token);
            await Events.PublishAsync("event:Continue", null, new(Guid.NewGuid().ToString("N")), _deadline.Token);
            await WaitForEndAsync(run);
        }

        internal async Task WaitForEndAsync(string run)
        {
            while ((await Runs.GetAsync(new(run), _deadline.Token)).Run?.View.Header.EndedAt is null) await Task.Delay(20, _deadline.Token);
        }

        internal async Task<IReadOnlyList<(string Id, string? Run, bool Skipped)>> WaitForOccurrencesAsync(
            Func<IReadOnlyList<(string Id, string? Run, bool Skipped)>, bool> until)
        {
            while (true)
            {
                await using var scope = await OpenScopeAsync();
                var rows = (await scope.ServiceProvider.GetRequiredService<RuntimeDbContext>().KernelScheduleOccurrences.AsNoTracking().ToListAsync(_deadline.Token))
                    .Select(row => (row.Id, row.ActorReference, row is { ActorReference: null, RetiredAtUtcTicks: not null })).ToList();
                if (until(rows)) return rows;
                await Task.Delay(50, _deadline.Token);
            }
        }

        /// <summary>Whether the engine itself knows of a run that still needs this executable.</summary>
        internal ValueTask<bool?> HasLiveExecutableAsync(string executable) => _services.GetRequiredService<KernelShellStorage>()
            .BindPreparedStartQualification(EmbeddedTenant.Bind(Scope.Value)).HasLiveExecutableAsync(executable, _deadline.Token);

        internal async Task DeleteFinishedRunsAsync()
        {
            var store = await _services.GetRequiredService<KernelShellStorage>().OpenAsync(_deadline.Token);
            await store.DeleteFinishedRunsAsync(_services, EmbeddedTenant.Bind(Scope.Value), _deadline.Token);
        }

        internal async Task<long> CountAsync(string table)
        {
            await using DbConnection connection = _stores.Foundation is { } postgres
                ? new NpgsqlConnection(postgres) : new SqliteConnection($"Data Source={_stores.FoundationPath};Pooling=False");
            await connection.OpenAsync(_deadline.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT count(*) FROM \"{table}\"";
            return (long)(await command.ExecuteScalarAsync(_deadline.Token))!;
        }

        private ValueTask<AsyncServiceScope> OpenScopeAsync() => _services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);

        public async ValueTask DisposeAsync()
        {
            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                await new StopKernelShell(_shell).TerminateAsync(stop.Token);
            await _services.DisposeAsync();
            await _stores.DisposeAsync();
            _deadline.Dispose();
        }
    }
}
