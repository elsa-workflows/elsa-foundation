using Elsa.Api.Capabilities;
using Elsa.Api.Capabilities.Extensions;
using Elsa.Api.Capabilities.Models;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Diagnostics.StructuredLogs.Api;
using Elsa.Diagnostics.StructuredLogs.Core;
using Elsa.Diagnostics.StructuredLogs.Core.Live;
using Elsa.Diagnostics.StructuredLogs.Core.Sources;
using Elsa.Diagnostics.StructuredLogs.Core.Storage;
using Microsoft.Extensions.Options;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Api.AspNetCore;
using Elsa.Diagnostics.StructuredLogs.Capture;
using Elsa.Diagnostics.StructuredLogs.Authorization;
using Elsa.Diagnostics.StructuredLogs.Live;
using Elsa.Diagnostics.StructuredLogs.Sources;
using Elsa.Diagnostics.StructuredLogs.Storage;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Diagnostics.StructuredLogs;

/// <summary>
/// Captures the log events of the shell that enables it into a store and exposes them over HTTP (recent history,
/// known sources) and Server-Sent Events (live tail). Loggers resolved from the root host are not captured. The store
/// is in memory unless a persistence feature replaces it.
/// </summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.structured-logs")]
[ManifestFeatureCategory("Diagnostics")]
[ManifestFeatureCategory("Observability")]
[ShellFeature(
    name: "DiagnosticsStructuredLogs",
    DisplayName = "Diagnostics: Structured Logs",
    Description = "Captures structured log entries and exposes them for live tailing and recent-history queries.",
    DependsOn = new object[] { typeof(ApiCapabilitiesFeature) }
)]
public class StructuredLogsFeature : IWebShellFeature
{
    [ManifestSetting(DisplayName = "Minimum level", Description = "Lowest log level captured into the diagnostics pipeline.", Category = "Diagnostics", DefaultValue = "Information")]
    public string MinimumLevel { get; set; } = LogLevel.Information.ToString();

    [ManifestSetting(DisplayName = "Buffer capacity", Description = "Maximum number of recent entries retained in memory.", Category = "Diagnostics", DefaultValue = "2000")]
    public int BufferCapacity { get; set; } = 2000;

    [ManifestSetting(DisplayName = "Service name", Description = "Identifies the local log source. Defaults to the process name.", Category = "Diagnostics")]
    public string? ServiceName { get; set; }

    [ManifestSetting(DisplayName = "Source display name", Description = "UI label for the local log source.", Category = "Diagnostics")]
    public string? SourceDisplayName { get; set; }

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddElsaEndpoints();
        services.AddApiCapabilitySource<StructuredLogsApiCapabilitySource>();
        var minimumLevel = Enum.TryParse<LogLevel>(MinimumLevel, ignoreCase: true, out var parsed)
            ? parsed
            : LogLevel.Information;

        services.Configure<StructuredLogsOptions>(options =>
        {
            options.MinimumLevel = minimumLevel;
            options.BufferCapacity = BufferCapacity;
        });

        services.AddSingleton<InMemoryStructuredLogStore>();
        services.TryAddSingleton<IStructuredLogStore>(sp => sp.GetRequiredService<InMemoryStructuredLogStore>());

        services.AddSingleton<InMemoryStructuredLogLiveFeed>();
        services.AddSingleton<IStructuredLogLiveFeed>(sp => sp.GetRequiredService<InMemoryStructuredLogLiveFeed>());
        services.AddSingleton<IStructuredLogLivePublisher>(sp => sp.GetRequiredService<InMemoryStructuredLogLiveFeed>());

        services.AddSingleton(sp => new StructuredLogSink(
            sp.GetRequiredService<IStructuredLogStore>(),
            sp.GetRequiredService<IStructuredLogLivePublisher>()));
        services.AddSingleton<IStructuredLogSink>(sp => new DeferredStructuredLogSink(
            () => sp.GetRequiredService<StructuredLogSink>()));

        services.AddSingleton<IStructuredLogSourceProvider>(_ => new LocalStructuredLogSourceProvider(ServiceName, SourceDisplayName));

        services.AddSingleton<StructuredLogEntrySerializer>();
        services.AddSingleton<StructuredLogSseFormatter>();
        services.AddSingleton(provider =>
            new StructuredLogSseWriter(provider.GetRequiredService<StructuredLogSseFormatter>()));
        services.AddSingleton<StructuredLogFilterBinder>();
        services.AddPermissionContributor<StructuredLogsPermissionContributor>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, StructuredLogCaptureProvider>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        StructuredLogsApi.MapStructuredLogsApi(endpoints);
}

internal sealed class StructuredLogsApiCapabilitySource(IOptions<StructuredLogsOptions> options) : IApiCapabilitySource
{
    public ValueTask<IReadOnlyCollection<ApiCapabilityDeclaration>> GetCapabilitiesAsync(CancellationToken cancellationToken = default) =>
        ValueTask.FromResult<IReadOnlyCollection<ApiCapabilityDeclaration>>([new(
            "elsa.api.structured-logs", 1,
            [new("structured-logs", options.Value.RecentPath.TrimStart('/')),
             new("structured-log-sources", options.Value.SourcesPath.TrimStart('/')),
             new("structured-log-stream", options.Value.StreamPath.TrimStart('/'))],
            "DiagnosticsStructuredLogs")]);
}
