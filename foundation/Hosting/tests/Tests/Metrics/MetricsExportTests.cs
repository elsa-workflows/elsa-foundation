using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Text;
using Elsa.Foundation.Hosting.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry.Metrics;
using Xunit;

namespace Elsa.Foundation.Hosting.Tests.Metrics;

public sealed class MetricsExportTests
{
    [Fact]
    public async Task A_host_with_an_endpoint_sends_what_Elsa_measured_until_it_stopped()
    {
        await using var collector = await Collector.StartAsync();
        using (var host = Host(new()
        {
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = collector.Address,
            ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf",
            ["OTEL_RESOURCE_ATTRIBUTES"] = "deployment.environment.name=test-site",
        }))
        {
            await host.StartAsync();
            using var elsa = new Meter("Elsa.Tests.Export");
            using var other = new Meter("Other.Tests.Export");
            other.CreateCounter<long>("other.tests.export").Add(1);
            // The regular interval is a minute, so what arrives was sent because the host ended.
            elsa.CreateCounter<long>("elsa.tests.export").Add(1);
            await host.StopAsync();
        }

        var sent = collector.Received;
        Assert.Contains("elsa.tests.export", sent);
        Assert.DoesNotContain("other.tests.export", sent);
        Assert.Contains("test-site", sent);
    }

    [Theory]
    [InlineData(null, "elsa")]
    [InlineData("orders", "orders")]
    public void The_service_name_is_elsa_unless_the_operator_names_it(string? configured, string expected)
    {
        using var host = Host(new() { ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://127.0.0.1:1", ["OTEL_SERVICE_NAME"] = configured });

        var resource = OpenTelemetry.ProviderExtensions.GetResource(host.Services.GetRequiredService<MeterProvider>());

        Assert.Equal(expected, resource.Attributes.Single(attribute => attribute.Key == "service.name").Value);
    }

    [Fact]
    public void A_host_without_an_endpoint_measures_and_sends_nothing()
    {
        using var host = Host([]);

        Assert.Null(host.Services.GetService<MeterProvider>());
    }

    private static IHost Host(Dictionary<string, string?> settings)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateEmptyApplicationBuilder(new());
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddMetricsExport();
        return builder.Build();
    }

    private sealed class Collector(WebApplication app, ConcurrentQueue<string> bodies) : IAsyncDisposable
    {
        public string Address => app.Urls.Single();
        // The names travel as plain UTF-8 inside the protobuf body.
        public string Received => string.Concat(bodies);

        public static async Task<Collector> StartAsync()
        {
            var bodies = new ConcurrentQueue<string>();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            app.MapPost("/v1/metrics", async (HttpRequest request) =>
            {
                using var body = new MemoryStream();
                await request.Body.CopyToAsync(body);
                bodies.Enqueue(Encoding.UTF8.GetString(body.ToArray()));
            });
            await app.StartAsync();
            return new(app, bodies);
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }
}
