using System.Data.Common;
using System.Text;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Http;
using Elsa.ActorFoundation.Hosting;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Primitives.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>What an Ephemeral workflow that a request starts leaves in the database (ADR 0099).</summary>
public sealed class KernelEphemeralStartTests
{
    private const string Secret = "secret-7f3a91";
    private static readonly PersistenceScope Scope = new(PersistenceScope.DefaultValue);
    private static readonly ValueProtectionPolicy Sensitive = new(DurableValueLifecycle.Instance, DurableValueStorage.Inline, isSensitive: true);

    [Theory]
    [InlineData(PersistenceMode.Ephemeral, PersistenceMode.Balanced)]
    [InlineData(null, PersistenceMode.Ephemeral)]
    public async Task A_run_that_finishes_answers_its_request_and_leaves_no_record(PersistenceMode? chosen, PersistenceMode hostDefault)
    {
        await using var host = await Host.StartAsync(false, Workflow(chosen, Respond), hostDefault);

        var reply = await host.RequestAsync();

        Assert.Equal(EventReplyStatus.Replied, reply.Status);
        Assert.Contains(Secret, reply.Item!.Value.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(await host.ListRunsAsync());
        host.AssertNothingStored(Secret);
    }

    [Fact]
    public async Task A_run_whose_caller_does_not_wait_runs_in_memory_too()
    {
        await using var host = await Host.StartAsync(false, Workflow(PersistenceMode.Ephemeral, Fault(Literal("message", "no stock", "String"))));

        var reply = await host.RequestAsync(withoutReply: true);

        Assert.Equal(EventReplyStatus.Accepted, reply.Status);
        // Only a fault leaves something behind that shows the run took place.
        while ((await host.ListRunsAsync()).Count == 0) await Task.Delay(20, host.Token);
        Assert.Equal(Contract.ActorStatus.Faulted, Assert.Single(await host.ListRunsAsync()).Header.Status);
    }

    [Fact]
    public Task A_run_that_faults_is_saved_without_its_values_on_Sqlite() => CheckFaultRecordAsync(postgres: false);

    [SkippableFact]
    public Task A_run_that_faults_is_saved_without_its_values_on_PostgreSql()
    {
        PostgresTestDatabase.RequireServer();
        return CheckFaultRecordAsync(postgres: true);
    }

    private static async Task CheckFaultRecordAsync(bool postgres)
    {
        await using var host = await Host.StartAsync(postgres, Workflow(PersistenceMode.Ephemeral, Fault(Literal("message", "no stock", "String"))));

        var reply = await host.RequestAsync();

        Assert.Equal((EventReplyStatus.Ended, EventRunStatus.Faulted), (reply.Status, reply.RunStatus));
        var run = Assert.Single(await host.ListRunsAsync());
        Assert.Equal((reply.RunId, Contract.ActorStatus.Faulted), (run.Header.Ref.Id, run.Header.Status));
        Assert.Contains("no stock", await host.ReadJournalAsync(run.Header.Ref), StringComparison.Ordinal);
        host.AssertNothingStored(Secret);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task One_sensitive_value_keeps_the_text_of_every_fault_out_of_the_record(bool usedByFaultingStep)
    {
        var secret = Request(Sensitive);
        var workflow = usedByFaultingStep
            ? Workflow(PersistenceMode.Ephemeral, Fault(secret))
            : Workflow(PersistenceMode.Ephemeral, WriteLine("sensitive", secret), Fault(Request(Durable)));
        await using var host = await Host.StartAsync(false, workflow);

        await host.RequestAsync();

        var run = Assert.Single(await host.ListRunsAsync());
        Assert.Contains("does not save", await host.ReadJournalAsync(run.Header.Ref), StringComparison.Ordinal);
        host.AssertNothingStored(Secret);

        static RuntimeInputBinding Request(ValueProtectionPolicy policy) => new("message", new ValueTypeDescriptor("Object"), policy,
            RuntimeInputBindingSource.ActivityResult, activityResult: new RuntimeActivityResultReference("start", "ParsedContent", null));
    }

    [Fact]
    public async Task A_sensitive_outcome_of_a_run_that_faults_stays_out_of_the_record()
    {
        var outcome = new RuntimeInputBinding(WorkflowIntrinsicInputKeys.Outcome, new ValueTypeDescriptor("Object"), Sensitive,
            RuntimeInputBindingSource.ActivityResultMember, Selection(["key"]),
            activityResult: new RuntimeActivityResultReference("start", "ParsedContent", null));
        await using var host = await Host.StartAsync(false, Workflow(PersistenceMode.Ephemeral, RegisteredParallelTests.Fork(null,
            Fault(Literal("message", "no stock", "String")), Intrinsic("finish", WorkflowIntrinsicKind.Finish, null, outcome))));

        await host.RequestAsync();

        var run = Assert.Single(await host.ListRunsAsync());
        Assert.Equal(Contract.ActorStatus.Faulted, run.Header.Status);
        host.AssertNothingStored(Secret);
    }

    [Fact]
    public async Task The_caller_learns_of_the_fault_when_the_database_refuses_the_record()
    {
        await using var host = await Host.StartAsync(false, Workflow(PersistenceMode.Ephemeral, Fault(Literal("message", "no stock", "String"))));
        await using (var connection = new SqliteConnection($"Data Source={host.Stores.FoundationPath};Pooling=False"))
            await ExecuteAsync(connection, "CREATE TRIGGER refuse BEFORE INSERT ON elsa_engine_actor BEGIN SELECT RAISE(ABORT, 'refused'); END");

        var reply = await host.RequestAsync();

        Assert.Equal((EventReplyStatus.Ended, EventRunStatus.Faulted, null), (reply.Status, reply.RunStatus, reply.RunId));
    }

    [SkippableFact]
    public async Task The_caller_learns_of_the_fault_while_the_database_is_away()
    {
        PostgresTestDatabase.RequireServer();
        await using var host = await Host.StartAsync(true, Workflow(PersistenceMode.Ephemeral, Fault(Literal("message", "no stock", "String"))));
        // Every save of a run ends all connections, as a restart of the server does.
        await using var connection = new NpgsqlConnection(host.Stores.Foundation);
        await ExecuteAsync(connection, """
                CREATE FUNCTION go_away() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN
                    PERFORM pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid();
                    RAISE EXCEPTION 'going away' USING ERRCODE = '57P01';
                END $$;
                CREATE TRIGGER go_away BEFORE INSERT ON elsa_engine_actor FOR EACH ROW EXECUTE FUNCTION go_away();
                """);

        var reply = await host.RequestAsync();

        Assert.Equal((EventReplyStatus.Ended, EventRunStatus.Faulted, null), (reply.Status, reply.RunStatus, reply.RunId));
        // The host still tries to save the run, and would not stop in time.
        NpgsqlConnection.ClearPool(connection);
        await using var restored = new NpgsqlConnection(host.Stores.Foundation);
        await ExecuteAsync(restored, "DROP TRIGGER go_away ON elsa_engine_actor");
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static ExecutableNode Respond => Node("respond", Types.WriteHttpResponse,
        [Literal("StatusCode", 200, "Int32"), Result("Body", "start", "ParsedContent")]);

    private static ExecutableNode Fault(RuntimeInputBinding message) => Node("fault", Types.Fault, [message]);

    private static WorkflowExecutable Workflow(PersistenceMode? mode, params ExecutableNode[] steps)
    {
        var model = ExecutableOf("ephemeral-v1", "ephemeral", Sequence("sequence",
            [Node("start", Types.HttpEndpoint, [Literal("Path", "ephemeral"), Literal("SupportedMethods", new[] { "POST" }),
                Literal("CanStartWorkflow", true, "Boolean")]),
            SetOutput("output", "copy", Result("value", "start", "ParsedContent")), .. steps]));
        return new(model.Identity, model.RootActivity, model.ResumeTargets, model.CreatedAt, model.CompatibilityMetadata, model.InputContract,
            model.Dependencies, model.RuntimeRequirements, model.StorageDriverRequirements, model.IncidentStrategy, mode, model.WorkflowVariables);
    }

    private sealed class Host : IAsyncDisposable
    {
        private readonly CancellationTokenSource _deadline = new(TimeSpan.FromSeconds(60));
        private readonly KernelTestStores _stores;
        private readonly ServiceProvider _services;
        private readonly KernelShellRuntime _shell;
        private readonly Contract.BoundScope _tenant = EmbeddedTenant.Bind(Scope.Value);

        private Host(KernelTestStores stores, PersistenceMode defaultMode)
        {
            _stores = stores;
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddLogging(builder => builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
            KernelRuntimeFixture.Add(services, stores.Provider, stores.Runtime);
            new WorkflowsRuntimeKernelHostingFeature
                { Provider = stores.Provider, SqlitePath = stores.FoundationPath, PostgresConnectionString = stores.Foundation }.ConfigureServices(services);
            var kernel = new WorkflowsRuntimeKernelFeature { DefaultPersistenceMode = defaultMode };
            kernel.ConfigureServices(services);
            new Elsa.Http.HttpFeature().ConfigureServices(services);
            new KernelActivitiesHttpFeature().ConfigureServices(services);
            RegisterFixtureActivities(services, projectPrototypeRequests: false);
            UseRegisteredHttpActivities(services);
            kernel.PostConfigureServices(services);
            _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            _shell = _services.GetRequiredService<KernelShellRuntime>();
        }

        internal KernelTestStores Stores => _stores;
        internal CancellationToken Token => _deadline.Token;

        internal static async Task<Host> StartAsync(bool postgres, WorkflowExecutable workflow, PersistenceMode defaultMode = PersistenceMode.Balanced)
        {
            var host = new Host(await KernelTestStores.CreateAsync(postgres, CancellationToken.None), defaultMode);
            await using var scope = await host._services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            var services = scope.ServiceProvider;
            await services.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(host.Token);
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(workflow, host.Token);
            var (id, now) = (workflow.Identity, DateTimeOffset.UtcNow);
            var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
                id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
            var published = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                new(workflow, source, KernelServing.DefaultSlotName, "publish", WorkflowActivationSource.Publishing, 0), host.Token);
            Assert.True(published.Succeeded, published.Diagnostic);
            await new StartKernelShell(host._shell).InitializeAsync(host.Token);
            return host;
        }

        internal async Task<EventReply> RequestAsync(bool withoutReply = false)
        {
            var slot = Assert.Single(_services.GetRequiredService<KernelServing>().Slots);
            var index = _services.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Request);
            var trigger = Assert.Single(KernelActivationCoordinator.DescribeTriggers(slot.Workflow, index.ActivityTypes, slot: slot));
            var request = JsonSerializer.SerializeToElement(new { method = "POST", path = "ephemeral", body = new { key = Secret } });
            while (true)
            {
                var reply = await _services.GetRequiredService<IWorkflowEvents>().RequestAsync(trigger.Start!.Key, request,
                    new RequestOptions(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow.AddSeconds(10), ServedStart: trigger.ServedStart)
                        { StartWithoutReply = withoutReply }, Token);
                // A host that just started may not own a partition yet.
                if (reply.Status != EventReplyStatus.Refused) return reply;
                await Task.Delay(50, Token);
            }
        }

        internal async Task<IReadOnlyList<Contract.ActorView>> ListRunsAsync() =>
            (await (await _shell.ReadAsync(Token)).ListAsync(_tenant, new(), cancellationToken: Token)).Items;

        internal async Task<string> ReadJournalAsync(Contract.ActorRef run)
        {
            var page = await _services.GetRequiredService<KernelRuns>().ReadSequencedJournalAsync(run, 0, null, 64, Token);
            return string.Join('\n', page!.Items.Select(item => item.Entry));
        }

        /// <summary>Searches the whole kernel store, so a value is found wherever it would have been written.</summary>
        internal void AssertNothingStored(string value)
        {
            if (_stores.FoundationPath is { } path)
            {
                // The database and its write-ahead log.
                foreach (var file in new[] { path, path + "-wal" }.Where(File.Exists))
                    Assert.True(Read(file).AsSpan().IndexOf(Encoding.UTF8.GetBytes(value)) < 0, $"{Path.GetFileName(file)} holds the value.");
                return;
            }
            using var connection = new NpgsqlConnection(_stores.Foundation);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT database_to_xml(true, false, '')::text";
            Assert.DoesNotContain(value, (string)command.ExecuteScalar()!, StringComparison.Ordinal);

            static byte[] Read(string file)
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var content = new MemoryStream();
                stream.CopyTo(content);
                return content.ToArray();
            }
        }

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
