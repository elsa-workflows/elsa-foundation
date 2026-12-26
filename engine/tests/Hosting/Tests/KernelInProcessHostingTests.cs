using Elsa.Workflows.Engine.Serving;
using CShells;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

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
            await Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.ActorFoundationMigrations.ApplySqliteAsync(
                $"Data Source={actorPath}", new(), token);

            await using var app = InProcessShellHost.Build(directory.FullName, "Sqlite", connection, shell => _ = storeFromAnotherFeature
                // The host comes first, so it cannot see the provider yet when it configures its own services.
                ? shell.WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature => feature.Provider = "custom")
                    .WithFeature<CustomEngineStoreFeature>(feature => feature.Path = actorPath)
                : shell.WithFeature<WorkflowsRuntimeKernelInProcessHostingFeature>(feature => feature.SqlitePath = actorPath));
            app.MapGet("/", () => "host route");
            var registry = app.Services.GetRequiredService<IShellRegistry>();
            var shell = await registry.GetOrActivateAsync(InProcessShellHost.ShellName, token);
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

                await InProcessShellHost.RunAsync(shell, await InProcessShellHost.PublishAsync(shell, token), token);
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
