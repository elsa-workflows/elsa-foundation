using System.Net;
using System.Net.Http.Json;
using CShells.Lifecycle;
using Elsa.ActorFoundation.Hosting;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHost;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>PostgreSQL defaults (#6350): one connection string gives the atomic path with no settings; separate databases fall back.</summary>
public sealed partial class KernelPublishedExecuteTests
{
    [Fact]
    public void A_shared_kernel_store_installs_in_the_prepare_phase_before_the_ef_modules_migrate()
    {
        var services = new ServiceCollection();
        new WorkflowsRuntimeKernelHostingFeature { Provider = "PostgreSql" }.ConfigureServices(services);
        var registration = Assert.Single(services.Select(descriptor => descriptor.ImplementationInstance).OfType<ShellInitializerRegistration>(),
            candidate => candidate.InitializerType == typeof(InstallSharedKernelStore));
        Assert.Equal(LifecyclePhase.Prepare, registration.Phase);
        // After the composition validators (-100 to -49) and before EfModuleMigrator (0).
        Assert.InRange(registration.Order, -48, -1);
    }

    [SkippableFact]
    public async Task PostgreSql_one_connection_string_takes_the_atomic_path_with_no_settings()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var database = await SharedPostgresDatabase.CreateAsync("defaults_shared", deadline.Token);
        await using var app = await BuildAtomicHostAsync(null, database.ConnectionString, null, deadline.Token,
            firstTurn: null, owners: null, atomicAdmission: null);
        // A host-owned migration (OpenIddict's, say) can create its tables before the shell starts: the kernel still installs.
        await using (var foreign = new Npgsql.NpgsqlConnection(database.ConnectionString))
        {
            await foreign.OpenAsync(deadline.Token);
            await using var create = new Npgsql.NpgsqlCommand("""CREATE TABLE "HostOwnedBeforeTheShell" ("Id" text PRIMARY KEY)""", foreign);
            await create.ExecuteNonQueryAsync(deadline.Token);
        }
        var storage = await RunDefaultsAsync(app, deadline.Token);
        Assert.True(storage.AtomicPostgresAdmission);
        Assert.True(storage.AtomicPostgresFirstTurn);
        Assert.Equal(KernelShellStorage.DefaultOwners, storage.AtomicPostgresFirstTurnOwners);
        // The kernel took the Runtime store's string, which carries the shared Npgsql defaults.
        await using var runtime = await app.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
        var connection = runtime.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.GetConnectionString();
        Assert.Equal(connection, storage.AtomicAdmissionConnectionString);
        Assert.Equal(EfPostgresConnectionDefaults.Apply(database.ConnectionString), connection);
    }

    [SkippableFact]
    public async Task PostgreSql_a_shared_database_with_a_kernel_table_but_no_store_marker_is_refused()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var database = await SharedPostgresDatabase.CreateAsync("defaults_stale", deadline.Token);
        await using (var foreign = new Npgsql.NpgsqlConnection(database.ConnectionString))
        {
            await foreign.OpenAsync(deadline.Token);
            // A kernel table its install creates by DDL of its own, left without the store marker.
            await using var create = new Npgsql.NpgsqlCommand("""CREATE TABLE "FoundationRootBirths" ("Id" text PRIMARY KEY)""", foreign);
            await create.ExecuteNonQueryAsync(deadline.Token);
        }
        await using var app = await BuildAtomicHostAsync(null, database.ConnectionString, null, deadline.Token,
            firstTurn: null, owners: null, atomicAdmission: null);
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            app.Services.GetRequiredService<KernelShellRuntime>().InstallSharedStoreFirstAsync(deadline.Token));
        Assert.Contains("FoundationRootBirths", refused.Message, StringComparison.Ordinal);
    }

    [SkippableFact]
    public async Task PostgreSql_explicit_settings_override_the_defaults_on_one_connection_string()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var database = await SharedPostgresDatabase.CreateAsync("defaults_explicit", deadline.Token);
        await using var app = await BuildAtomicHostAsync(null, database.ConnectionString, null, deadline.Token,
            firstTurn: null, owners: null, atomicAdmission: false);
        var storage = await RunDefaultsAsync(app, deadline.Token);
        Assert.False(storage.AtomicPostgresAdmission);
        Assert.False(storage.AtomicPostgresFirstTurn);
        Assert.Equal(1, storage.AtomicPostgresFirstTurnOwners);
    }

    [SkippableFact]
    public async Task PostgreSql_separate_databases_fall_back_to_the_pin_first_path()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SharedDatabase)), SharedDatabaseRequired);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        await using var foundation = await SharedPostgresDatabase.CreateAsync("defaults_foundation", deadline.Token);
        await using var runtimeDatabase = await SharedPostgresDatabase.CreateAsync("defaults_runtime", deadline.Token);
        await using var app = await BuildAtomicHostAsync(foundation.ConnectionString, runtimeDatabase.ConnectionString, null, deadline.Token,
            firstTurn: null, owners: null, atomicAdmission: null);
        var storage = await RunDefaultsAsync(app, deadline.Token);
        Assert.False(storage.AtomicPostgresAdmission);
        Assert.False(storage.AtomicPostgresFirstTurn);
        Assert.Equal(1, storage.AtomicPostgresFirstTurnOwners);
        Assert.Equal(EfPostgresConnectionDefaults.Apply(foundation.ConnectionString), storage.AtomicAdmissionConnectionString);
    }

    // Publishes one workflow, starts the shell, runs the workflow to its end through Execute and returns the storage.
    private static async Task<KernelShellStorage> RunDefaultsAsync(Microsoft.AspNetCore.Builder.WebApplication app, CancellationToken token)
    {
        var executable = ExecutableOf("defaults-run", "defaults-run", Sequence("sequence",
            SetOutput("output", "message", Literal("value", "defaults"))));
        var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
        await using var publication = await scopes.CreateAsyncScopeAsync(Scope);
        var stores = publication.ServiceProvider;
        // The host's own order on an empty database: the Prepare step installs a shared kernel store before the EF modules
        // migrate (a no-op for a kernel database of its own), then Runtime migrates, then the shell starts.
        var shell = app.Services.GetRequiredService<KernelShellRuntime>();
        await shell.InstallSharedStoreFirstAsync(token);
        await stores.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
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
            var actor = new Contract.ActorRef(Assert.IsType<string>(receipt.WorkflowExecutionId));
            var reads = await shell.ReadAsync(token);
            Contract.ActorView? view;
            do
            {
                await Task.Delay(50, token);
                view = await reads.GetAsync(EmbeddedTenant.Bind(Scope.Value), actor, token);
            } while (view is null || view.Header.Status == Contract.ActorStatus.Running);
            Assert.Equal(Contract.ActorStatus.Finished, view.Header.Status);
            return app.Services.GetRequiredService<KernelShellStorage>();
        }
        finally { await shell.StopAsync(CancellationToken.None); }
    }
}
