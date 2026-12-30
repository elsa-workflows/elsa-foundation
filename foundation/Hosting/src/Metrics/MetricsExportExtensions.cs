using CShells.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace Elsa.Foundation.Hosting.Metrics;

/// <summary>Sends the metrics of an Elsa host to a monitoring tool.</summary>
public static class MetricsExportExtensions
{
    private const string Endpoint = "OTEL_EXPORTER_OTLP_ENDPOINT";

    /// <summary>
    /// Sends the metrics of Elsa, ASP.NET Core and .NET over OTLP when <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set, and does nothing
    /// otherwise. The other standard <c>OTEL_*</c> settings of the OpenTelemetry SDK apply too.
    /// </summary>
    public static void AddMetricsExport(this IHostApplicationBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration[Endpoint])) return;

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService("elsa")
                // Last, so that OTEL_SERVICE_NAME and OTEL_RESOURCE_ATTRIBUTES win over the default name.
                .AddEnvironmentVariableDetector())
            .WithMetrics(metrics => metrics
                // By name, because the engine and the features arrive as packages that this host never references.
                .AddMeter("Elsa.*", "Microsoft.AspNetCore.Hosting", "System.Runtime")
                .AddOtlpExporter());
        builder.Services.AddSingleton<IShellServiceExclusionProvider, MetricsExportShellExclusion>();
    }
}
