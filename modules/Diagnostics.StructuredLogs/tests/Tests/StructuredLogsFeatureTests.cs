using Elsa.Diagnostics.StructuredLogs.Api;
using Elsa.Diagnostics.StructuredLogs.Core;
using Elsa.Diagnostics.StructuredLogs.Core.Live;
using Elsa.Diagnostics.StructuredLogs.Core.Sources;
using Elsa.Diagnostics.StructuredLogs.Core.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Diagnostics.StructuredLogs.Tests;

public sealed class StructuredLogsFeatureTests
{
    // Kept beside the composition test: forwarding, the live feed and its publisher are one instance.
    [Fact]
    public void RegistersResolvableDiagnosticsServices()
    {
        var services = new ServiceCollection();

        new StructuredLogsFeature().ConfigureServices(services);

        using var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<IStructuredLogStore>();
        Assert.NotNull(store);
        Assert.NotNull(provider.GetRequiredService<IStructuredLogLiveFeed>());
        Assert.NotNull(provider.GetRequiredService<IStructuredLogLivePublisher>());
        Assert.NotNull(provider.GetRequiredService<IStructuredLogSink>());
        // The live feed and its publisher are the same instance.
        Assert.Same(
            provider.GetRequiredService<IStructuredLogLiveFeed>(),
            provider.GetRequiredService<IStructuredLogLivePublisher>());
        Assert.NotNull(provider.GetRequiredService<IStructuredLogSourceProvider>());
        Assert.NotNull(provider.GetRequiredService<StructuredLogEntrySerializer>());
        Assert.NotNull(provider.GetRequiredService<StructuredLogSseFormatter>());
        Assert.NotNull(provider.GetRequiredService<StructuredLogSseWriter>());
        Assert.NotNull(provider.GetRequiredService<StructuredLogFilterBinder>());
        Assert.NotNull(provider.GetRequiredService<IOptions<StructuredLogsOptions>>().Value);
        Assert.Contains(provider.GetServices<ILoggerProvider>(), p => p.GetType().Name == "StructuredLogCaptureProvider");
    }

    [Fact]
    public void AppliesConfiguredOptions()
    {
        var services = new ServiceCollection();

        new StructuredLogsFeature
        {
            MinimumLevel = "Warning",
            BufferCapacity = 123
        }.ConfigureServices(services);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<StructuredLogsOptions>>().Value;

        Assert.Equal(LogLevel.Warning, options.MinimumLevel);
        Assert.Equal(123, options.BufferCapacity);
    }
}
