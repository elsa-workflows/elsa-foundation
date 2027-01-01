using Elsa.Actors.Hosting;
using System.Net;
using System.Net.Http.Json;
using CShells.Lifecycle;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Hosting;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>PostgreSQL defaults (#6350): one connection string gives the atomic path with no settings; separate databases fall back.</summary>
public sealed partial class EnginePublishedExecuteTests
{
    [Fact]
    public void The_engine_store_migrates_in_the_prepare_phase_with_the_other_ef_modules()
    {
        var services = new ServiceCollection();
        new WorkflowsRuntimeHostingFeature { Provider = ServerTestDatabase.Provider }.ConfigureServices(services);
        var registration = Assert.Single(services.Select(descriptor => descriptor.ImplementationInstance).OfType<ShellInitializerRegistration>(),
            candidate => candidate.InitializerType == typeof(PrepareEngineStore));
        Assert.Equal(LifecyclePhase.Prepare, registration.Phase);
        // After the composition validators (-100 to -49), at the order of EfModuleMigrator.
        Assert.Equal(0, registration.Order);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task One_connection_string_takes_the_atomic_path_with_no_settings()
    {
        ServerTestDatabase.RequireServer();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var database = await ServerTestDatabase.CreateAsync("defaults_shared", deadline.Token);
        await using var app = await BuildAtomicHostAsync(null, database.ConnectionString, null, deadline.Token,
            firstTurn: null, owners: null, atomicAdmission: null);
        // A host-owned migration (OpenIddict's, say) can create its tables before the shell starts: the engine still installs.
        await ServerTestDatabase.ExecuteAsync(database.ConnectionString, """CREATE TABLE "HostOwnedBeforeTheShell" ("Id" int PRIMARY KEY)""", deadline.Token);
        var storage = await RunDefaultsAsync(app, deadline.Token);
        Assert.True(storage.AtomicAdmission);
        Assert.True(storage.AtomicFirstTurn);
        Assert.Equal(4, storage.AtomicFirstTurnOwners);
        // The engine took the Runtime store's string, which carries the shared Npgsql defaults on PostgreSQL.
        Assert.Equal(ServerTestDatabase.Provider == "PostgreSql" ? EfPostgresConnectionDefaults.Apply(database.ConnectionString) : database.ConnectionString,
            storage.AtomicAdmissionConnectionString);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task Explicit_settings_override_the_defaults_on_one_connection_string()
    {
        ServerTestDatabase.RequireServer();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var database = await ServerTestDatabase.CreateAsync("defaults_explicit", deadline.Token);
        await using var app = await BuildAtomicHostAsync(null, database.ConnectionString, null, deadline.Token,
            firstTurn: null, owners: null, atomicAdmission: false);
        var storage = await RunDefaultsAsync(app, deadline.Token);
        Assert.False(storage.AtomicAdmission);
        Assert.False(storage.AtomicFirstTurn);
        Assert.Equal(1, storage.AtomicFirstTurnOwners);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task Separate_databases_fall_back_to_the_pin_first_path()
    {
        ServerTestDatabase.RequireServer();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var foundation = await ServerTestDatabase.CreateAsync("defaults_foundation", deadline.Token);
        await using var runtimeDatabase = await ServerTestDatabase.CreateAsync("defaults_runtime", deadline.Token);
        await using var app = await BuildAtomicHostAsync(foundation.ConnectionString, runtimeDatabase.ConnectionString, null, deadline.Token,
            firstTurn: null, owners: null, atomicAdmission: null);
        var storage = await RunDefaultsAsync(app, deadline.Token);
        Assert.False(storage.AtomicAdmission);
        Assert.False(storage.AtomicFirstTurn);
        Assert.Equal(1, storage.AtomicFirstTurnOwners);
        Assert.Equal(ServerTestDatabase.Provider == "PostgreSql" ? EfPostgresConnectionDefaults.Apply(foundation.ConnectionString) : foundation.ConnectionString,
            storage.AtomicAdmissionConnectionString);
    }

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostgreSql_a_host_that_validates_runs_workflows_without_permission_to_create_tables(bool oneDatabase)
    {
        ServerTestDatabase.RequirePostgreSql();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        var user = $"engine_app_{Guid.NewGuid():N}";
        var password = Guid.NewGuid().ToString("N");
        await ServerTestDatabase.ExecuteAsync(ServerTestDatabase.Server, $"CREATE ROLE {user} LOGIN PASSWORD '{password}'", token);
        try
        {
            await using var engine = await ServerTestDatabase.CreateAsync("restricted_engine", token);
            await using var runtime = await ServerTestDatabase.CreateAsync("restricted_runtime", token);
            var engineOwner = oneDatabase ? runtime.ConnectionString : engine.ConnectionString;
            // A pipeline applies the migrations as the owner of the database.
            await Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.EngineMigrations.ApplyAsync("PostgreSql", engineOwner, new(), cancellationToken: token);
            await using (var owner = await BuildAtomicHostAsync(null, runtime.ConnectionString, null, token))
            await using (var scope = await owner.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope))
                await scope.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
            foreach (var database in new[] { engine, runtime })
                await database.GrantDataAccessAsync(user, token);
            string As(string connection) => new Npgsql.NpgsqlConnectionStringBuilder(connection) { Username = user, Password = password }.ToString();

            await using var app = await BuildAtomicHostAsync(oneDatabase ? null : As(engine.ConnectionString), As(runtime.ConnectionString), null, token,
                firstTurn: null, owners: null, atomicAdmission: null,
                configureServices: services => services.Configure<EfMigrateOptions>(options => options.Policy = EfMigratePolicy.Validate));
            var storage = await RunDefaultsAsync(app, token, migrateRuntime: false);

            Assert.Equal(oneDatabase, storage.AtomicFirstTurn);
            await AssertCreationDeniedAsync("CREATE TABLE not_allowed (id integer)");
            await AssertCreationDeniedAsync("CREATE TEMPORARY TABLE not_allowed (id integer)");

            async Task AssertCreationDeniedAsync(string statement)
            {
                var denied = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
                    ServerTestDatabase.ExecuteAsync(As(engineOwner), statement, token));
                Assert.Equal(Npgsql.PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            }
        }
        finally { await ServerTestDatabase.ExecuteAsync(ServerTestDatabase.Server, $"DROP ROLE {user}", CancellationToken.None); }
    }

    // Publishes one workflow, starts the shell, runs the workflow to its end through Execute and returns the storage.
    private static async Task<EngineShellStorage> RunDefaultsAsync(Microsoft.AspNetCore.Builder.WebApplication app, CancellationToken token,
        bool migrateRuntime = true)
    {
        var executable = ExecutableOf("defaults-run", "defaults-run", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "defaults"))));
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        // The host's own order: the engine store and Runtime migrate, then the shell starts.
        var shell = app.Services.GetRequiredService<EngineShellRuntime>();
        await shell.PrepareStoreAsync(token);
        if (migrateRuntime) await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
        await stores.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
        var id = executable.Identity;
        var now = DateTimeOffset.UtcNow;
        var source = new WorkflowExecutableSourceReference("candidate", id.ArtifactId, "definition", id.DefinitionId, id.ArtifactVersion,
            id.DefinitionId, id.DefinitionVersionId, id.ArtifactVersion, now, now, WorkflowExecutableReferenceScope.Published);
        Assert.True((await stores.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(new(executable, source, "default",
            "publish-defaults", WorkflowActivationSource.Publishing, 0), token)).Succeeded);

        await shell.StartAsync(token);
        try
        {
            await app.StartAsync(token);
            var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
            using var http = new HttpClient { BaseAddress = new(address) };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/executables/{id.ArtifactId}/execute")
                { Content = JsonContent.Create(new { }) };
            request.Headers.Add("X-Fixture-Subject", "accepted");
            using var started = await http.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.OK, started.StatusCode);
            var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await started.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
            var actor = new ActorCore.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
            var reads = await shell.ReadAsync(token);
            ActorCore.ActorView? view;
            do
            {
                await Task.Delay(50, token);
                view = await reads.GetAsync(EmbeddedActorTenant.Bind(Scope.Value), actor, token);
            } while (view is null || view.Header.Status == ActorCore.ActorStatus.Running);
            Assert.Equal(ActorCore.ActorStatus.Finished, view.Header.Status);
            return app.Services.GetRequiredService<EngineShellStorage>();
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }
}
