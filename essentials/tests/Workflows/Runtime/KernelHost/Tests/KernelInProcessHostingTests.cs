using System.Text.Json;
using CShells;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Events;
using Elsa.Expressions;
using Elsa.Expressions.JavaScript.Jint;
using Elsa.Locking.FileSystem;
using Elsa.Persistence.EntityFramework;
using Elsa.Serialization.SystemText;
using Elsa.Tasks;
using Elsa.Workflows.Design.Validations;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Elsa.Workflows.Runtime.KernelHost.Tests.Compiled;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelInProcessHostingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Runtime_only_shell_runs_published_workflow_without_mapping_management_routes(bool storeFromAnotherFeature)
    {
        var directory = Directory.CreateTempSubdirectory("elsa-actor-in-process-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        try
        {
            var actorPath = Path.Join(directory.FullName, "actor.db");
            var connection = $"Data Source={Path.Join(directory.FullName, "runtime.db")}";
            await PrepareRuntimeStoreAsync(connection, token);
            await Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.ActorFoundationMigrations.ApplySqliteAsync(
                $"Data Source={actorPath}", new(), token);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory.FullName });
            builder.Services.Configure<EfMigrateOptions>(options => options.Policy = EfMigratePolicy.Validate);
            builder.Services.AddCShells(shells => shells
                .WithAssemblies(
                    typeof(WorkflowsRuntimeKernelInProcessHostingFeature).Assembly,
                    typeof(WorkflowsRuntimeKernelFeature).Assembly,
                    typeof(CustomEngineStoreFeature).Assembly,
                    typeof(WorkflowsPublishingFeature).Assembly,
                    typeof(WorkflowDesignValidationsFeature).Assembly,
                    typeof(RuntimeArtifactsEntityFrameworkCoreFeature).Assembly,
                    typeof(EventsFeature).Assembly,
                    typeof(TasksFeature).Assembly,
                    typeof(FileSystemLockingFeature).Assembly,
                    typeof(SerializationFeature).Assembly,
                    typeof(ExpressionsFeature).Assembly,
                    typeof(JintFeature).Assembly)
                .AddShell("default", shell => (storeFromAnotherFeature
                        // The host comes first, so it cannot see the provider yet when it configures its own services.
                        ? shell.WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature => feature.Provider = "custom")
                            .WithFeature<CustomEngineStoreFeature>(feature => feature.Path = actorPath)
                        : shell.WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature => feature.SqlitePath = actorPath))
                    .WithFeature<RuntimeArtifactsEntityFrameworkCoreFeature>(feature =>
                    {
                        feature.ConnectionString = connection;
                        // The existing EF store resolves its recovery codec during startup, even without HTTP.
                        feature.RecoveryContinuationSigningKey = new string('r', 32);
                    })
                    .WithFeature<RuntimePublicationEntityFrameworkCoreFeature>()
                    .WithFeature<FileSystemLockingFeature>(feature => feature.LocksFolderPath = Path.Join(directory.FullName, "locks"))
                    .WithFeature<SerializationFeature>()
                    .WithFeature<ExpressionsFeature>()));

            await using var app = builder.Build();
            app.MapGet("/", () => "host route");
            var registry = app.Services.GetRequiredService<IShellRegistry>();
            var shell = await registry.GetOrActivateAsync("default", token);
            try
            {
                var features = shell.ServiceProvider.GetRequiredService<ShellSettings>().EnabledFeatures;
                Assert.Contains(WorkflowsRuntimeKernelFeature.FeatureName, features);
                Assert.DoesNotContain("WorkflowsRuntimeKernelRetainedApi", features);
                Assert.DoesNotContain("ApiCapabilities", features);
                Assert.Equal(storeFromAnotherFeature ? 1 : 0,
                    shell.ServiceProvider.GetServices<IEngineStoreProvider>().OfType<CustomEngineStoreProvider>().Sum(provider => provider.Created));
                var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints);
                Assert.Equal("/", Assert.IsType<RouteEndpoint>(Assert.Single(routes)).RoutePattern.RawText);

                await using var scope = await shell.ServiceProvider.GetRequiredService<IServiceScopeFactory>()
                    .CreateAsyncScopeAsync(new PersistenceScope(PersistenceScope.DefaultValue));
                var services = scope.ServiceProvider;
                var executable = Executable(SetOutput("fixed-output", "message", Literal("value", "in-process", "String")));
                await services.GetRequiredService<IWorkflowExecutableStore>().SaveAsync(executable, token);
                var identity = executable.Identity;
                var now = DateTimeOffset.UtcNow;
                var source = new WorkflowExecutableSourceReference("fixture", identity.ArtifactId, "definition", identity.DefinitionId,
                    identity.ArtifactVersion, identity.DefinitionId, identity.DefinitionVersionId, identity.ArtifactVersion,
                    now, now, WorkflowExecutableReferenceScope.Published);
                var prepared = await services.GetRequiredService<IWorkflowActivationCoordinator>().ActivateAsync(
                    new(executable, source, "default", "fixture-activation", WorkflowActivationSource.Publishing, 0), token);
                Assert.True(prepared.Succeeded, prepared.Diagnostic);

                var receipt = await services.GetRequiredService<IWorkflowStartDispatcher>().DispatchAsync(
                    new(identity.ArtifactId, "fixture", runKind: WorkflowRunKind.PublishedRun,
                        provenanceRequirement: WorkflowExecutableProvenanceRequirement.RequireLiveReference), cancellationToken: token);
                Assert.Equal(WorkflowExecutionCommandDispatchStatus.Accepted, receipt.CommandDispatch.Status);
                var runs = services.GetRequiredService<KernelRuns>();
                var actor = new ActorRef(receipt.WorkflowExecutionId);
                ActorHeader? ended;
                do
                {
                    ended = (await runs.GetAsync(actor, token)).Run?.View.Header;
                    if (ended?.EndedAt is not null) break;
                    await Task.Delay(TimeSpan.FromMilliseconds(50), token);
                } while (true);

                Assert.Equal(ActorStatus.Finished, ended.Status);
                var output = await runs.ReadTerminalOutputAsync(actor, ended.EndedAt!.Value, includeValues: true, token);
                using var result = JsonDocument.Parse(Assert.IsType<byte[]>(output?.Values));
                Assert.Equal("in-process", result.RootElement.GetProperty("message").GetString());
            }
            finally
            {
                await registry.DrainAsync(shell);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Stands in for a package that brings its own engine store.</summary>
    [ShellFeature(name: "CustomEngineStore", DisplayName = "Custom engine store", Description = "Registers an engine store provider for the host tests.")]
    public sealed class CustomEngineStoreFeature : IShellFeature
    {
        public string Path { get; set; } = "";

        public void ConfigureServices(IServiceCollection services) =>
            services.AddSingleton<IEngineStoreProvider>(new CustomEngineStoreProvider("Custom", Path));
    }

    private static async Task PrepareRuntimeStoreAsync(string connection, CancellationToken token)
    {
        var services = new ServiceCollection().AddLogging();
        new RuntimeArtifactsEntityFrameworkCoreFeature { ConnectionString = connection }.ConfigureServices(services);
        await using var preparer = services.BuildServiceProvider();
        await using var scope = preparer.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<RuntimeDbContext>().Database.MigrateAsync(token);
    }
}
