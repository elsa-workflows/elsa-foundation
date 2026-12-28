using Elsa.Workflows.Engine.Serving;
using System.Data.Common;
using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.DispatchWorkflow.Design;
using Elsa.Activities.Http;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using ActorCore = Elsa.Actors.Core;
using Actor = Elsa.Workflows.Engine.Core;
using PersistenceMode = Elsa.Workflows.Runtime.Core.Models.PersistenceMode;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Sqlite_registered_child_uses_its_own_persistence_mode(bool wait, bool testRun)
    {
        var directory = Directory.CreateTempSubdirectory("registered-child-mode-");
        try
        {
            var path = Path.Combine(directory.FullName, "foundation.db");
            var connection = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
            var runtime = new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(directory.FullName, "runtime.db"), Pooling = false }.ToString();
            await CheckRegisteredChildModesAsync("Sqlite", path, connection, runtime, wait, testRun);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Registered_child_uses_its_own_persistence_mode(bool wait, bool testRun)
    {
        ServerTestDatabase.RequireServer();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var foundation = await ServerTestDatabase.CreateAsync("child_mode_foundation", budget.Token);
        await using var runtime = await ServerTestDatabase.CreateAsync("child_mode_runtime", budget.Token);
        await CheckRegisteredChildModesAsync(ServerTestDatabase.Provider, null, foundation.ConnectionString, runtime.ConnectionString, wait, testRun);
    }

    private static async Task CheckRegisteredChildModesAsync(string provider, string? sqlitePath,
        string foundation, string runtime, bool wait, bool testRun)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(65));
        var token = budget.Token;
        var scope = new PersistenceScope(PersistenceScope.DefaultValue);
        const string release = "release-mode-child";

        await CheckAsync(PersistenceMode.Durable, useResolver: false,
        [
            ("durable-balanced", PersistenceMode.Durable, PersistenceMode.Balanced, PersistenceMode.Balanced),
            ("durable-durable", PersistenceMode.Durable, PersistenceMode.Durable, PersistenceMode.Durable),
            ("balanced-durable", PersistenceMode.Balanced, PersistenceMode.Durable, PersistenceMode.Durable),
            ("balanced-balanced", PersistenceMode.Balanced, PersistenceMode.Balanced, PersistenceMode.Balanced),
            ("host-default", PersistenceMode.Balanced, null, PersistenceMode.Durable),
            ("ephemeral", PersistenceMode.Balanced, PersistenceMode.Ephemeral, testRun ? PersistenceMode.Balanced : null)
        ]);
        await CheckAsync(PersistenceMode.Balanced, useResolver: false,
            [("stock-default", PersistenceMode.Durable, null, PersistenceMode.Balanced)]);
        await CheckAsync(PersistenceMode.Balanced, useResolver: true,
            [("resolver", PersistenceMode.Balanced, null, PersistenceMode.Durable)]);

        async Task CheckAsync(PersistenceMode defaultMode, bool useResolver,
            (string Id, PersistenceMode Parent, PersistenceMode? Child, PersistenceMode? Expected)[] cases)
        {
            var resume = new List<(ActorCore.ActorRef Parent, ActorCore.ActorRef Child, WorkflowExecutableIdentity Identity, string State)>();
            await using (var app = Open(defaultMode, useResolver))
            {
                var tenant = ChildModeTenant(app);
                await using var scopeServices = await app.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(scope);
                var services = scopeServices.ServiceProvider;
                await services.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
                var shell = app.GetRequiredService<EngineShellRuntime>();
                await new StartEngineShell(shell).InitializeAsync(token);
                try
                {
                    var reads = await shell.ReadAsync(token);
                    var committed = Assert.IsAssignableFrom<Actor.IActorCommittedStateReads>(reads);
                    foreach (var (id, parentMode, childMode, expected) in cases)
                    {
                        var child = WithMode(ExecutableOf($"child-{id}", $"child-{id}", Sequence("root",
                            Node("wait", Types.Event, [Literal("EventName", release), Literal("CanStartWorkflow", false, "Boolean")]),
                            WriteLine("finish", Literal("text", "registered child continued")))), childMode);
                        var childSource = await PublishAsync(services, child);
                        var pin = JsonSerializer.Serialize(new WorkflowReferencePin(child.Identity, childSource), new JsonSerializerOptions(JsonSerializerDefaults.Web));
                        var dispatch = Node("dispatch", Types.Dispatch, [Literal("WorkflowDefinitionId", child.Identity.DefinitionId),
                            Literal("WaitForCompletion", wait, "Boolean")],
                            metadata: new Dictionary<string, string> { [WorkflowReferencePin.MetadataPrefix + "WorkflowDefinitionId"] = pin });
                        var root = testRun ? Sequence("root", dispatch) : Sequence("root",
                            Node("http", Types.HttpEndpoint, [Literal("Path", $"parent-{id}"), Literal("SupportedMethods", new[] { "POST" }),
                                Literal("CanStartWorkflow", true, "Boolean")]), dispatch);
                        var parent = WithMode(ExecutableOf($"parent-{id}", $"parent-{id}", root),
                            parentMode, dependencies: [new(child.Identity.ArtifactId, child.Identity.ArtifactHash, ["dispatch"])]);
                        var saved = await services.GetRequiredService<IWorkflowExecutableStore>().FindAsync(child.Identity.ArtifactId, token);
                        Assert.Equal(child.Identity, saved?.Identity);
                        Assert.Equal(childMode, saved!.PersistenceMode);
                        var births = expected is null ? await CountBirthsAsync() : 0;
                        var parentRef = testRun ? await StartChildModeTestRunAsync(services, parent) : await StartPublishedParentAsync();
                        var children = new Actor.ActorQuery(Labels: new Dictionary<string, string> { ["definition"] = child.Identity.DefinitionId });
                        var parentCheckpoint = await PollAsync(() => committed.ReadCommittedStateAsync(tenant, parentRef, token),
                            checkpoint => checkpoint is not null && (checkpoint.Parked || checkpoint.Status != ActorCore.ActorStatus.Running ||
                                wait && expected is not null && ReadState(checkpoint).Waits.Values.Any(item => item.Kind == "child")), token);
                        Assert.False(parentCheckpoint!.Parked);
                        var parentState = ReadState(parentCheckpoint);
                        Assert.Equal(parentMode.ToString(), parentState.Mode);
                        if (expected is null)
                        {
                            Assert.Equal(ActorCore.ActorStatus.Faulted, parentCheckpoint.Status);
                            var view = await reads.GetAsync(tenant, parentRef, token);
                            Assert.Null(view!.Park);
                            Assert.Equal(births + 1, await CountBirthsAsync());
                            Assert.Empty((await reads.ListAsync(tenant, children, cancellationToken: token)).Items);
                            continue;
                        }

                        Assert.Equal(wait ? ActorCore.ActorStatus.Running : ActorCore.ActorStatus.Finished, parentCheckpoint.Status);
                        var listed = await PollAsync(() => reads.ListAsync(tenant, children, cancellationToken: token),
                            page => page.Items.Count != 0, token);
                        var childActor = Assert.Single(listed.Items);
                        Assert.Equal(wait ? parentRef : (ActorCore.ActorRef?)null, childActor.Header.Parent);
                        if (testRun)
                            Assert.Null(await reads.GetAsync(EmbeddedTenant.Bind(scope.Value), childActor.Header.Ref, token));
                        var checkpoint = await PollAsync(() => committed.ReadCommittedStateAsync(tenant, childActor.Header.Ref, token),
                            item => item is not null && (item.Parked || item.Status != ActorCore.ActorStatus.Running ||
                                ReadState(item).Waits.Values.Any(wait => wait.Kind == "event")), token);
                        Assert.False(checkpoint!.Parked);
                        Assert.Equal(ActorCore.ActorStatus.Running, checkpoint.Status);
                        Assert.Equal(child.Identity, EngineExecutableSelection.Read(childActor.Header.Type, childActor.Header.TypeData)?.Executable);
                        Assert.Equal(expected.ToString(), ReadState(checkpoint).Mode);
                        if (wait)
                            Assert.Equal(childActor.Header.Ref.Id, Assert.Single(parentState.Waits.Values, item => item.Kind == "child").Key);
                        else
                            Assert.DoesNotContain(parentState.Waits.Values, item => item.Kind == "child");
                        resume.Add((parentRef, childActor.Header.Ref, child.Identity, checkpoint.State!));

                        async Task<ActorCore.ActorRef> StartPublishedParentAsync()
                        {
                            await PublishAsync(services, parent);
                            var slot = app.GetRequiredService<EngineServing>().Slots.Single(item => item.DefinitionId == parent.Identity.DefinitionId);
                            var index = app.GetRequiredKeyedService<ITriggerIndex>(TriggerReach.Request);
                            var trigger = Assert.Single(EngineActivationCoordinator.DescribeTriggers(slot.Workflow, index.ActivityTypes, slot: slot));
                            var start = Assert.IsType<TriggerStart>(trigger.Start);
                            var admission = await app.GetRequiredService<IWorkflowEvents>().RequestAsync(start.Key,
                                JsonSerializer.SerializeToElement(new { method = "POST", path = $"parent-{id}" }),
                                new RequestOptions($"mode-{id}", DateTimeOffset.UtcNow.AddSeconds(5), ServedStart: trigger.ServedStart)
                                    { StartWithoutReply = true }, token);
                            Assert.Equal(EventReplyStatus.Accepted, admission.Status);
                            return new(Assert.IsType<string>(admission.RunId));
                        }
                    }
                }
                finally { await StopRegisteredModeShellAsync(shell); }
            }

            // Recreate the owner on the same stores and verify every committed child before releasing its wait.
            await using var reopened = Open(PersistenceMode.Balanced, useResolver: false);
            var reopenedTenant = ChildModeTenant(reopened);
            var nextShell = reopened.GetRequiredService<EngineShellRuntime>();
            await new StartEngineShell(nextShell).InitializeAsync(token);
            try
            {
                var reads = await nextShell.ReadAsync(token);
                var committed = Assert.IsAssignableFrom<Actor.IActorCommittedStateReads>(reads);
                var ingress = await nextShell.IngressAsync(token);
                foreach (var (parent, child, identity, state) in resume)
                {
                    Assert.Equal(state, (await committed.ReadCommittedStateAsync(reopenedTenant, child, token))?.State);
                    var actor = await reads.GetAsync(reopenedTenant, child, token);
                    Assert.Equal(identity, EngineExecutableSelection.Read(actor!.Header.Type, actor.Header.TypeData)?.Executable);
                    var delivery = await ingress.SendAsync(reopenedTenant, new ActorCore.Target.Ref(child), "release-once", NativeKinds.Resume,
                        JsonSerializer.Serialize(new ResumeStimulus(release)), cancellationToken: token);
                    Assert.Equal(ActorCore.AdmissionOutcome.Accepted, delivery.Outcome);
                    foreach (var reference in new[] { child, parent })
                        await PollAsync(() => reads.GetAsync(reopenedTenant, reference, token),
                            view => view?.Header.Status == ActorCore.ActorStatus.Finished, token);
                }
            }
            finally { await StopRegisteredModeShellAsync(nextShell); }
        }

        ActorCore.BoundScope ChildModeTenant(IServiceProvider app) =>
            testRun ? app.GetRequiredService<EngineTestRuns>().Reads.Tenant : EmbeddedTenant.Bind(scope.Value);

        async Task<ActorCore.ActorRef> StartChildModeTestRunAsync(IServiceProvider services, WorkflowExecutable parent)
        {
            var now = DateTimeOffset.UtcNow;
            var test = new WorkflowTestScope(Guid.NewGuid().ToString("N"), now.AddMinutes(30), scope.Value, new(scope.Value));
            var identity = parent.Identity;
            await services.GetRequiredService<IWorkflowTestScopeStore>().CreateAsync(test, now, token);
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(parent, token);
            await services.GetRequiredService<IWorkflowExecutableSourceReferenceStore>().SaveAsync(
                new WorkflowExecutableSourceReference(test.ScopeId, identity.ArtifactId, "workflow-draft-snapshot", "draft:child-mode",
                    identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion,
                    now, null, WorkflowExecutableReferenceScope.TestRun, ExpiresAt: test.ExpiresAt, TenantId: test.TenantId), token);
            var request = new WorkflowExecutionStartDispatchRequest(identity.ArtifactId, "workflow-designer-test-run",
                workflowExecutionId: null, idempotencyKey: null, metadata: null, variables: null, inputs: null, stimulusInput: null,
                triggerNodeId: null, runKind: WorkflowRunKind.TestRun, sourceSelection: new(sourceReferenceId: test.ScopeId),
                provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference, parentWorkflowExecutionId: null,
                correlationId: null, tenantId: scope.Value, partition: test.Partition,
                authority: WorkflowExecutionAuthoritySnapshot.CreateRoot("workflow-designer-test-run",
                    new Dictionary<string, string> { ["elsa.identity.subject-id"] = "accepted", ["elsa.identity.subject-kind"] = "persisted-user" }),
                dispatchNestingDepth: 0, testScope: test);
            var receipt = await services.GetRequiredService<IWorkflowDirectTestRunDispatcher>().DispatchAsync(request,
                WorkflowExecutableReferenceScope.TestRun, cancellationToken: token);
            Assert.True(receipt.CommandDispatch.Status == WorkflowExecutionCommandDispatchStatus.Accepted, receipt.CommandDispatch.Reason);
            return new(Assert.IsType<string>(receipt.WorkflowExecutionId));
        }

        ServiceProvider Open(PersistenceMode defaultMode, bool useResolver)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddLogging(builder => builder.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning));
            if (testRun) services.AddSingleton<IWorkflowExecutableStartPolicy>(new FixturePolicy(WorkflowRunKind.TestRun));
            if (useResolver) services.AddSingleton<IRuntimePersistenceModeResolver, RegisteredChildModeResolver>();
            EngineRuntimeFixture.Add(services, provider, runtime);
            new WorkflowsRuntimeHostingFeature
                { Provider = provider, SqlitePath = sqlitePath, ConnectionString = sqlitePath is null ? foundation : null }
                .ConfigureServices(services);
            new WorkflowsEngineFeature { DefaultPersistenceMode = defaultMode }.ConfigureServices(services);
            new Elsa.Http.HttpFeature().ConfigureServices(services);
            new ActivitiesHttpFeature().ConfigureServices(services);
            InstallActivities(services);
            new WorkflowsEngineFeature().PostConfigureServices(services);
            return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        }

        async Task<WorkflowExecutableSourceProvenance> PublishAsync(IServiceProvider services, WorkflowExecutable executable)
        {
            var identity = executable.Identity;
            await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
            var now = TimeProvider.System.GetUtcNow();
            var source = new WorkflowExecutableSourceReference("candidate", identity.ArtifactId, "definition", identity.DefinitionId,
                identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion, now, now,
                WorkflowExecutableReferenceScope.Published);
            var activation = $"publish-{identity.ArtifactId}";
            var published = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(executable, source,
                EngineServing.DefaultSlotName, activation, WorkflowActivationSource.Publishing, 0), token);
            Assert.True(published.Succeeded, published.Diagnostic);
            return new(WorkflowActivationReferenceIdentity.Create(activation), "definition", identity.DefinitionId, identity.ArtifactVersion,
                identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion, activation,
                WorkflowActivationSlotIdentity.Create(identity.DefinitionId, EngineServing.DefaultSlotName));
        }

        async Task<long> CountBirthsAsync()
        {
            await using DbConnection db = sqlitePath is null ? ServerTestDatabase.Connect(foundation) : new SqliteConnection(foundation);
            await db.OpenAsync(token);
            await using var command = db.CreateCommand();
            command.CommandText = """SELECT count(*) FROM "elsa_engine_root" """;
            return Convert.ToInt64(await command.ExecuteScalarAsync(token));
        }
    }

    private static WorkflowExecutable WithMode(WorkflowExecutable model, PersistenceMode? mode,
        WorkflowExecutableDependency[]? dependencies = null)
    {
        var contract = new WorkflowExecutableInputContract(WorkflowExecutableInputContract.CurrentVersion, []);
        var edges = dependencies ?? model.Dependencies;
        var hash = new Elsa.Workflows.Runtime.Services.Executables.WorkflowExecutableHasher().ComputeHash(
            model.RootActivity, contract, edges, mode, model.WorkflowVariables, model.IncidentStrategy, model.ValuePolicies);
        return new(model.Identity with { ArtifactHash = hash }, model.RootActivity, model.CreatedAt,
            model.CompatibilityMetadata, model.IncidentStrategy, contract, edges, model.RuntimeRequirements,
            model.StorageDriverRequirements, mode, model.WorkflowVariables, model.ValuePolicies);
    }

    private static NativeState ReadState(Actor.CommittedActorCheckpoint checkpoint) =>
        Assert.IsType<NativeState>(JsonSerializer.Deserialize<NativeState>(Assert.IsType<string>(checkpoint.State)));

    private static async Task<T> PollAsync<T>(Func<ValueTask<T>> read, Func<T, bool> ready, CancellationToken token)
    {
        while (true)
        {
            var value = await read();
            if (ready(value)) return value;
            await Task.Delay(25, token);
        }
    }

    private static async Task StopRegisteredModeShellAsync(EngineShellRuntime shell)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await new StopEngineShell(shell).TerminateAsync(budget.Token);
    }

    private sealed class RegisteredChildModeResolver : IRuntimePersistenceModeResolver
    {
        public PersistenceMode Default => PersistenceMode.Balanced;

        public PersistenceMode Resolve(WorkflowExecutable executable) =>
            executable.PersistenceMode ?? (executable.Identity.ArtifactId == "child-resolver" ? PersistenceMode.Durable : PersistenceMode.Balanced);
    }
}
