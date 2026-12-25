using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.Activities;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Activities.DispatchWorkflow.Runtime.Constants;
using Elsa.Activities.Http;
using Elsa.Activities.Primitives;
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
using Kernel.Foundation.Contracts;
using Kernel.Native;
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
            Node("start", Types.Timer, [Literal("Interval", "PT1S", "String")]), Wait())), "Singleton"));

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
    public Task An_event_does_not_start_a_second_run_on_Sqlite() => CheckEventsAsync(postgres: false);

    [SkippableFact]
    public Task An_event_does_not_start_a_second_run_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckEventsAsync(postgres: true);
    }

    private static async Task CheckEventsAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, WithActivationStrategy(StartedByEvent("job"), "Singleton"), StartedByEvent("other"));

        await host.PublishEventAsync("Start");
        var first = Assert.Single(await host.WaitForRunsAsync("job", 1));
        await host.PublishEventAsync("Start");
        await host.WaitForRunsAsync("other", 2);
        await host.WaitForEventStartsAsync();

        await host.EndAsync(first.Id);
        await host.PublishEventAsync("Start");

        // The second event is not made up for.
        await host.WaitForRunsAsync("other", 3);
        await host.WaitForEventStartsAsync();
        Assert.Equal(2, (await host.RunsAsync("job")).Count);
        Assert.Equal(0, await host.CountAsync("elsa_engine_prepared_start"));
    }

    [Fact]
    public async Task An_event_starts_a_correlated_workflow_only_with_a_correlation_id()
    {
        await using var host = await Host.StartAsync(false, WithActivationStrategy(StartedByEvent("job"), "CorrelatedSingleton"), StartedByEvent("other"),
            Sender("send", null), Sender("send-A", "A"), Sender("send-B", "B"));

        var expected = 0;
        foreach (var sender in new[] { "send", "send-A", "send-A", "send-B" })
        {
            await host.StartAsync(sender);
            await host.WaitForRunsAsync("other", ++expected);
            await host.WaitForEventStartsAsync();
        }

        Assert.Equal(["A", "B"], (await host.RunsAsync("job")).Select(run => run.CorrelationId).Order());

        static WorkflowExecutable Sender(string id, string? correlationId) => ExecutableOf(id, id, Sequence("sequence",
            Node("send", Types.PublishEvent, [Literal("EventName", "Start", "String"), Literal("CorrelationId", correlationId, "String")])));
    }

    [Fact]
    public Task A_workflow_that_another_one_starts_ends_when_a_run_is_active_on_Sqlite() => CheckChildrenAsync(postgres: false);

    [SkippableFact]
    public Task A_workflow_that_another_one_starts_ends_when_a_run_is_active_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckChildrenAsync(postgres: true);
    }

    private static async Task CheckChildrenAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, WithActivationStrategy(WithInputs(Waiting("job")), "Singleton"),
            Caller("call", "job", wait: true), Caller("send", "job", wait: false));
        var active = (await host.StartAsync("job")).WorkflowExecutionId!;

        foreach (var (caller, status) in new[] { ("call", "Faulted"), ("send", "Dispatched") })
        {
            var parent = (await host.StartAsync(caller)).WorkflowExecutionId!;
            await host.WaitForEndAsync(parent);
            Assert.Equal(status, await host.ReadOutputAsync(parent, "status"));
        }
        foreach (var refused in (await host.WaitForRunsAsync("job", 3)).Where(run => run.Id != active))
        {
            await host.WaitForEndAsync(refused.Id);
            Assert.Contains($"run '{active}' is active", await host.ReadFaultAsync(refused.Id), StringComparison.Ordinal);
        }

        await host.EndAsync(active);
        var last = (await host.StartAsync("call")).WorkflowExecutionId!;
        var child = Assert.Single(await host.WaitForRunsAsync("job", 4), run => !run.Ended).Id;
        await host.WaitUntilWaitingAsync(child);
        Assert.Equal(("Rejected", child), ((await host.StartAsync("job")) is var second ? (second.CommandDispatchStatus, second.ActiveWorkflowExecutionId) : default));

        await host.EndAsync(child);
        await host.WaitForEndAsync(last);
        Assert.Equal("Completed", await host.ReadOutputAsync(last, "status"));
    }

    [Fact]
    public Task Only_one_of_the_workflows_that_start_together_runs_on_Sqlite() => CheckBulkAsync(postgres: false);

    [SkippableFact]
    public Task Only_one_of_the_workflows_that_start_together_runs_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckBulkAsync(postgres: true);
    }

    private static async Task CheckBulkAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, WithActivationStrategy(WithInputs(Waiting("job")), "Singleton"),
            ExecutableOf("bulk", "bulk", Node("bulk", BulkDispatchWorkflowsConstants.ActivityType, [Literal("Items", new[] { 1, 2, 3 }, "Object")],
                Structure(BulkDispatchWorkflowsConstants.StructureKind, new { dispatch = "call" }),
                [Slot(BulkDispatchWorkflowsConstants.DispatchSlotName, Call("job", wait: true))], version: "1.1.0")));

        var bulk = (await host.StartAsync("bulk")).WorkflowExecutionId!;
        var runs = await host.WaitForRunsAsync("job", 3, ended: 2);
        await host.EndAsync(Assert.Single(runs, run => !run.Ended).Id);

        await host.WaitForEndAsync(bulk);
    }

    [Fact]
    public Task A_run_can_claim_its_key_again_and_others_wait_for_its_end_on_Sqlite() => CheckClaimsAsync(postgres: false);

    [SkippableFact]
    public Task A_run_can_claim_its_key_again_and_others_wait_for_its_end_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckClaimsAsync(postgres: true);
    }

    private static async Task CheckClaimsAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, Waiting("job"));
        var runs = new List<string>();
        for (var i = 0; i < 4; i++) runs.Add((await host.StartAsync("job")).WorkflowExecutionId!);

        var holders = await Task.WhenAll(runs.Select(host.ClaimAsync));

        var winner = runs[Array.FindIndex(holders, holder => holder is null)];
        Assert.Equal(3, holders.Count(holder => holder == winner));
        // A turn whose commit was lost runs again.
        Assert.Null(await host.ClaimAsync(winner));

        await host.EndAsync(winner);

        var next = (await host.StartAsync("job")).WorkflowExecutionId!;
        Assert.Null(await host.ClaimAsync(next));
    }

    [Fact]
    public async Task A_workflow_that_another_one_starts_has_the_correlation_id_of_its_parent()
    {
        await using var host = await Host.StartAsync(false, WithActivationStrategy(WithInputs(Waiting("job")), "CorrelatedSingleton"),
            Caller("call", "job", wait: true));

        var refused = (await host.StartAsync("call")).WorkflowExecutionId!;
        await host.WaitForEndAsync(refused);
        Assert.Equal("Faulted", await host.ReadOutputAsync(refused, "status"));

        await host.StartAsync("call", correlationId: "A");
        await host.WaitUntilWaitingAsync(Assert.Single(await host.WaitForRunsAsync("job", 2), run => run.CorrelationId == "A").Id);
        Assert.Equal("Rejected", (await host.StartAsync("job", correlationId: "A")).CommandDispatchStatus);
        Assert.Equal("Accepted", (await host.StartAsync("job", correlationId: "B")).CommandDispatchStatus);
    }

    [Fact]
    public async Task A_workflow_that_another_one_starts_ends_when_its_strategy_fails()
    {
        await using var host = await Host.StartAsync(false, WithActivationStrategy(WithInputs(Waiting("job")), "Failing"), Caller("call", "job", wait: true));

        var parent = (await host.StartAsync("call")).WorkflowExecutionId!;
        await host.WaitForEndAsync(parent);

        Assert.Equal("Faulted", await host.ReadOutputAsync(parent, "status"));
        Assert.Equal("no key", await host.ReadFaultAsync(Assert.Single(await host.RunsAsync("job")).Id));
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

    private static WorkflowExecutable Waiting(string id) => ExecutableOf(id, id, Sequence("sequence", Wait()));

    private static WorkflowExecutable StartedByEvent(string id) => ExecutableOf(id, id, Sequence("sequence",
        Node("start", Types.Event, [Literal("EventName", "Start", "String"), Literal("CanStartWorkflow", true, "Boolean")]), Wait()));

    private static WorkflowExecutable Caller(string id, string target, bool wait) => ExecutableOf(id, id, Sequence("sequence",
        Call(target, wait), SetOutput("status", "status", Result("value", "call", "Status"))));

    private static ExecutableNode Call(string target, bool wait) =>
        Node("call", Types.Dispatch, [Literal("WorkflowDefinitionId", target, "String"), Literal("WaitForCompletion", wait, "Boolean")]);

    private static ExecutableNode Wait() =>
        Node("wait", Types.Event, [Literal("EventName", "Continue", "String"), Literal("CanStartWorkflow", false, "Boolean")]);

    private static WorkflowExecutable Requested() => ExecutableOf("job", "job", Sequence("sequence",
        Node("start", Types.HttpEndpoint, [Literal("Path", "job"), Literal("SupportedMethods", new[] { "POST" }), Literal("CanStartWorkflow", true, "Boolean")]),
        Wait()));

    private sealed class FailingStrategy : IWorkflowActivationStrategy
    {
        public string Alias => "Failing";
        public string DisplayName => "Failing";
        public string Description => "Failing";
        public bool RequiresCorrelationId => false;
        public string GetExclusiveKey(WorkflowActivationContext context) => throw new InvalidOperationException("no key");
    }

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
            new ActivitiesPrimitivesFeature().ConfigureServices(services);
            new DispatchWorkflowDesignFeature().ConfigureServices(services);
            RegisterFixtureActivities(services, projectPrototypeRequests: false);
            UseRegisteredHttpActivities(services);
            UseRegisteredActivities(services, Types.Event, Types.PublishEvent, Types.Dispatch, BulkDispatchWorkflowsConstants.ActivityType);
            services.AddSingleton<IWorkflowActivationStrategy, FailingStrategy>();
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
                new Elsa.Activities.RequestOptions(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddSeconds(10), ServedStart: trigger.ServedStart)
                    { StartWithoutReply = withoutReply }, _deadline.Token).AsTask();
        }

        internal Task PublishEventAsync(string name) =>
            Events.PublishAsync("event:" + name, null, new(Guid.NewGuid().ToString("N")), _deadline.Token).AsTask();

        /// <summary>Sends every waiting run on, and waits for the end of this one.</summary>
        internal async Task EndAsync(string run)
        {
            await WaitUntilWaitingAsync(run);
            await PublishEventAsync("Continue");
            await WaitForEndAsync(run);
        }

        internal async Task WaitUntilWaitingAsync(string run)
        {
            while (!await Runs.IsWaitingAsync(new(run), _deadline.Token)) await Task.Delay(20, _deadline.Token);
        }

        internal async Task WaitForEndAsync(string run)
        {
            while ((await Runs.GetAsync(new(run), _deadline.Token)).Run?.View.Header.EndedAt is null) await Task.Delay(20, _deadline.Token);
        }

        internal async Task<string?> ReadFaultAsync(string run) => await Runs.ReadFaultAsync(new(run), _deadline.Token);

        internal async Task<string?> ReadOutputAsync(string run, string name)
        {
            var view = (await Runs.GetAsync(new(run), _deadline.Token)).Run!.Value.View;
            var output = await Runs.ReadTerminalOutputAsync(view.Header.Ref, view.Header.EndedAt!.Value, true, _deadline.Token);
            return JsonNode.Parse(output!.Values!)![name]?.GetValue<string>();
        }

        internal async Task<IReadOnlyList<(string Id, string? CorrelationId, bool Ended)>> RunsAsync(string workflow)
        {
            var runs = new List<(string, string?, bool)>();
            await foreach (var (actor, _) in Runs.ListAsync(workflow, _deadline.Token))
                runs.Add((actor.Header.Ref.Id, actor.Header.Labels.GetValueOrDefault(NativeLabels.CorrelationId), actor.Header.EndedAt is not null));
            return runs;
        }

        internal async Task<IReadOnlyList<(string Id, string? CorrelationId, bool Ended)>> WaitForRunsAsync(string workflow, int count, int ended = 0)
        {
            while (true)
            {
                var runs = await RunsAsync(workflow);
                if (runs.Count >= count && runs.Count(run => run.Ended) >= ended) return runs;
                await Task.Delay(20, _deadline.Token);
            }
        }

        /// <summary>Waits until each start that a published event asked for was made or refused.</summary>
        internal async Task WaitForEventStartsAsync()
        {
            var starts = _services.GetRequiredService<KernelShellStorage>().BindEventStarts(EmbeddedTenant.Bind(Scope.Value));
            while ((await starts.ListAsync(null, _deadline.Token)).Count > 0) await Task.Delay(20, _deadline.Token);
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

        /// <summary>Claims one key for this run, and returns the other run that holds it.</summary>
        internal async Task<string?> ClaimAsync(string run) => (await _services.GetRequiredService<KernelShellStorage>()
            .ClaimExclusiveKeyAsync(EmbeddedTenant.Bind(Scope.Value), new(run), "key", _deadline.Token))?.Id;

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
