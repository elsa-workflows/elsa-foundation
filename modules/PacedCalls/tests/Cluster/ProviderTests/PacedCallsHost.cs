using System.Net.Http.Json;
using System.Text.Json;
using CShells.DependencyInjection;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Hosting;
using Elsa.PacedCalls.Core;
using Elsa.PacedCalls.Http;
using Elsa.PacedCalls.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.PacedCalls.Cluster.ProviderTests;

/// <summary>An app with Elsa and paced calls, in a process of its own.</summary>
internal static class PacedCallsHost
{
    internal const string HostHeader = "X-Host";

    internal sealed record Settings(string Name, string Provider, string ConnectionString, EndpointSettings[] Endpoints);

    internal sealed record EndpointSettings(string Name, Uri Address, bool RecognizesRepeats);

    /// <summary>Runs until the test asks for a stop with a line, or until the test itself has ended and the pipe closes.</summary>
    private static async Task Main(string[] args)
    {
        var settings = JsonSerializer.Deserialize<Settings>(args.Single())!;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.AddSingleton(new ReportClient(settings.Endpoints));
        builder.Services.AddElsa(elsa => UseDatabase(elsa, settings).ApplyMigrationsAtStart().AddActivity<ReportOutcome>().AddWorkflow<OrderWorkflow>());
        builder.Services.AddCShells(shells => shells
            .WithAssemblies(typeof(PacedCallsFeature).Assembly, typeof(PacedCallsEntityFrameworkCoreFeature).Assembly, typeof(ExternalEndpointsFeature).Assembly)
            .ConfigureAllShells(shell => shell
                .WithFeature<PacedCallsEntityFrameworkCoreFeature>(feature =>
                {
                    feature.Provider = settings.Provider;
                    feature.ConnectionString = settings.ConnectionString;
                })
                .WithFeature<ExternalEndpointsFeature>(feature => feature.Settings = settings)));

        await using var app = builder.Build();
        app.MapPost("/orders", (Order order, IWorkflowRunner runner) => runner.RunAsync<OrderWorkflow, Order>(order));
        app.MapGet("/calls", CountCallsAsync);
        await app.StartAsync();
        Console.WriteLine(HostProcess.ReadyLine + app.Urls.Single());
        await Console.In.ReadLineAsync();
        await app.StopAsync();
    }

    /// <summary>All calls that the module still keeps, also the finished ones that no workflow has taken yet.</summary>
    private static async Task<int> CountCallsAsync(IShellRegistry shells, CancellationToken cancellationToken)
    {
        var shell = await shells.GetOrActivateAsync("default", cancellationToken);
        await using var scope = shell.ServiceProvider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<PacedCallsDbContext>().Set<PacedCall>().CountAsync(cancellationToken);
    }

    private static ElsaBuilder UseDatabase(ElsaBuilder elsa, Settings settings) => settings.Provider switch
    {
        "PostgreSql" => elsa.UsePostgreSql(settings.ConnectionString),
        "SqlServer" => elsa.UseSqlServer(settings.ConnectionString),
        "MySql" => elsa.UseMySql(settings.ConnectionString),
        _ => throw new ArgumentOutOfRangeException(nameof(settings))
    };
}

[ShellFeature(name: "ExternalEndpoints", DependsOn = ["PacedCalls"])]
public sealed class ExternalEndpointsFeature : IShellFeature
{
    internal PacedCallsHost.Settings Settings { get; set; } = null!;

    public void ConfigureServices(IServiceCollection services)
    {
        foreach (var endpoint in Settings.Endpoints)
            services.AddPacedHttpEndpoint(
                    new PacedEndpoint
                    {
                        Name = endpoint.Name,
                        MaxParallelCalls = ExternalEndpoint.MaxParallelCalls,
                        MinInterval = ExternalEndpoint.MinInterval,
                        CallTimeout = TimeSpan.FromSeconds(10),
                        RecognizesRepeats = endpoint.RecognizesRepeats,
                        FailuresBeforeClosing = ExternalEndpoint.FailuresBeforeClosing,
                        RetryDelay = new(TimeSpan.FromMilliseconds(500), 2, TimeSpan.FromSeconds(2)),
                        TestDelay = new(TimeSpan.FromSeconds(1), 1, TimeSpan.FromSeconds(1))
                    },
                    new PacedHttpSettings { BaseAddress = endpoint.Address })
                .ConfigureHttpClient(client => client.DefaultRequestHeaders.Add(PacedCallsHost.HostHeader, Settings.Name));
    }
}

/// <param name="Step">Names the step of the workflow run that reported.</param>
public sealed record Report(int Number, string Outcome, string Step);

public sealed class ReportClient
{
    private readonly Dictionary<string, HttpClient> _endpoints;

    internal ReportClient(PacedCallsHost.EndpointSettings[] endpoints) =>
        _endpoints = endpoints.ToDictionary(endpoint => endpoint.Name, endpoint => new HttpClient { BaseAddress = endpoint.Address });

    public async Task SendAsync(string endpoint, Report report, CancellationToken cancellationToken) =>
        (await _endpoints[endpoint].PostAsJsonAsync("reports", report, cancellationToken)).EnsureSuccessStatusCode();
}
