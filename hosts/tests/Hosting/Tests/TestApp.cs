using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Hosting.Tests;

/// <summary>One instance of an app that embeds Elsa. It stops before it is disposed, as an app's Run() does.</summary>
internal sealed class TestApp : IAsyncDisposable
{
    private readonly IHost _host;

    public TestApp(Action<ElsaBuilder> configure, Action<IServiceCollection>? configureServices = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IPriceList, TenEach>();
        configureServices?.Invoke(builder.Services);
        builder.Services.AddElsa(configure);
        _host = builder.Build();
    }

    public IWorkflowRunner Runner => _host.Services.GetRequiredService<IWorkflowRunner>();

    public Task StartAsync(CancellationToken cancellationToken) => _host.StartAsync(cancellationToken);

    public Task MigrateElsaAsync(CancellationToken cancellationToken) => _host.MigrateElsaAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }

    private sealed class TenEach : IPriceList
    {
        public decimal PriceOf(string orderId) => 10m;
    }
}
