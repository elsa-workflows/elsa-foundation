using CShells;
using CShells.AspNetCore.Configuration;
using CShells.AspNetCore.Extensions;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Elsa.Api.AspNetCore;
using Elsa.Http;
using Elsa.Http.Core.Routing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using Xunit;

namespace Elsa.Architecture.Tests;

/// <summary>
/// The route table inside a real CShells shell: it must see the endpoints of the host, and must not outlive its shell.
/// </summary>
/// <remarks>
/// Not parallel with other tests, because what is still in memory can only be judged when nothing else allocates.
/// </remarks>
[Collection(Name)]
public sealed class DynamicHttpRouteCompositionTests
{
    public const string Name = nameof(DynamicHttpRouteCompositionTests);

    [Fact]
    public async Task A_workflow_route_at_the_address_of_a_host_endpoint_is_refused()
    {
        await using var app = await StartHttpShellHostAsync();

        var shell = app.Services.GetRequiredService<IShellRegistry>().GetActive("default")
            ?? throw new InvalidOperationException("The test shell was not activated.");
        await using var scope = shell.ServiceProvider.CreateAsyncScope();
        var routeTable = scope.ServiceProvider.GetRequiredService<IRouteTable>();
        routeTable.Replace([new("safe/{id}", "GET", "trigger 1")]);

        var refusal = Assert.Throws<InvalidOperationException>(() => routeTable.Replace([new("module/orders/{id}", "POST", "trigger 2")]));

        Assert.Contains("Elsa.Orders", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("trigger 2", refusal.Message, StringComparison.Ordinal);
        Assert.Equal("safe/{id}", Assert.Single(routeTable.Routes).Template);
    }

    [Fact]
    public async Task Root_route_outside_workflow_base_does_not_conflict_with_endpoint_relative_workflow_route()
    {
        await using var app = await StartHttpShellHostAsync("/module/orders/{name}");
        var shell = app.Services.GetRequiredService<IShellRegistry>().GetActive("default")
            ?? throw new InvalidOperationException("The test shell was not activated.");
        await using var scope = shell.ServiceProvider.CreateAsyncScope();
        var routeTable = scope.ServiceProvider.GetRequiredService<IRouteTable>();

        routeTable.Replace([new("module/orders/{id}", "POST", "trigger 1")]);

        Assert.Equal("module/orders/{id}", Assert.Single(routeTable.Routes).Template);
    }

    [Fact]
    public async Task Custom_workflow_base_path_is_composed_into_real_shell_collision_validation()
    {
        await using var app = await StartHttpShellHostAsync("/hooks/module/orders/{name}", "/hooks");
        var shell = app.Services.GetRequiredService<IShellRegistry>().GetActive("default")
            ?? throw new InvalidOperationException("The test shell was not activated.");
        await using var scope = shell.ServiceProvider.CreateAsyncScope();
        var routeTable = scope.ServiceProvider.GetRequiredService<IRouteTable>();

        var refusal = Assert.Throws<InvalidOperationException>(() => routeTable.Replace([new("module/orders/{id}", "POST", "trigger 1")]));

        Assert.Contains("/hooks/module/orders/{id}", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("Elsa.Orders", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Repeated_http_shell_reload_releases_the_shell_and_its_routes()
    {
        // An async test method keeps the last cycle's WebApplication on its state machine until the
        // assertion finishes, so the last shell/DI/state-owner roots never collect. The OpenAPI
        // collectibility fixture is synchronous for the same reason.
        var evidence = RunCollectibleShellCycles();

        // Work that a shell queued on the thread pool holds it until that work has run. On a busy machine
        // that takes seconds, so wait for a time, not for a number of collections.
        var waited = Stopwatch.StartNew();
        while (evidence.Any(item => item.Reference.IsAlive) && waited.Elapsed < TimeSpan.FromSeconds(30))
        {
            ForceCollection();
            Thread.Sleep(50);
        }

        Assert.NotEmpty(evidence);
        var live = evidence
            .Where(item => item.Reference.IsAlive)
            .Select(item => item.Label)
            .ToArray();
        Assert.True(live.Length == 0, $"Still alive after the reload: {string.Join(", ", live)}.");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static List<LabeledReference> RunCollectibleShellCycles()
    {
        var evidence = new List<LabeledReference>();
        for (var cycle = 0; cycle < 4; cycle++)
        {
            evidence.AddRange(RunCollectibleShellCycle(cycle));
            ForceCollection();
        }

        return evidence;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static LabeledReference[] RunCollectibleShellCycle(int cycle)
    {
        var app = StartHttpShellHostAsync().GetAwaiter().GetResult();
        try
        {
            var registry = app.Services.GetRequiredService<IShellRegistry>();
            var shell = registry.GetActive("default")
                ?? throw new InvalidOperationException("The test shell was not activated.");
            var evidence = PublishRoutes(shell, cycle);
            var reload = registry.ReloadAsync("default").GetAwaiter().GetResult();
            reload.Drain?.WaitAsync().GetAwaiter().GetResult();

            // A code-first blueprint is intentionally read-only, so CShells retains disposed shell history for
            // diagnostics during reload. Disposing this real host is the supported unload boundary that releases
            // the registry and all of its historical shell/provider roots.
            app.StopAsync().GetAwaiter().GetResult();
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            return evidence;
        }
        catch
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            throw;
        }
    }

    private static async Task<WebApplication> StartHttpShellHostAsync(
        string moduleRoute = "/workflows/http/module/orders/{name}",
        string workflowBasePath = "/workflows/http")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.Configure<HttpRoutePublicationOptions>(options => options.BasePath = workflowBasePath);

        builder.Services.AddCShellsAspNetCore(shells => shells
            .WithAssemblies(typeof(HttpFeature).Assembly)
            .AddShell("default", shell => shell.WithFeatures("Http"))
            .WithWebRouting(options => options.EnablePathRouting = true));

        var app = builder.Build();
        app.MapPost(moduleRoute, () => Results.Ok())
            .WithOwner("Elsa.Orders")
            .WithSecurityDisposition(EndpointSecurityDispositionMetadata.NamedPolicy("orders.read", "Elsa.Orders"));
        app.MapShells();
        await app.StartAsync();

        var shell = await app.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync("default");
        var settings = shell.ServiceProvider.GetRequiredService<ShellSettings>();
        Assert.Contains("Http", settings.EnabledFeatures);
        return app;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static LabeledReference[] PublishRoutes(
        IShell shell,
        int cycle)
    {
        using var scope = shell.ServiceProvider.CreateScope();
        var routeTable = scope.ServiceProvider.GetRequiredService<IRouteTable>();
        routeTable.Replace([new($"orders/{cycle}", "GET", "a trigger")]);
        return [
            Label($"cycle-{cycle}/shell", shell),
            Label($"cycle-{cycle}/shell-services", shell.ServiceProvider),
            Label($"cycle-{cycle}/scope-services", scope.ServiceProvider),
            Label($"cycle-{cycle}/route-table", routeTable),
            Label($"cycle-{cycle}/route", routeTable.Routes[0])
        ];
    }

    private static LabeledReference Label(string label, object target) => new(label, new WeakReference(target));

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void ForceCollection()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    private readonly record struct LabeledReference(string Label, WeakReference Reference);
}

[CollectionDefinition(DynamicHttpRouteCompositionTests.Name, DisableParallelization = true)]
public sealed class DynamicHttpRouteCompositionTestCollection;
