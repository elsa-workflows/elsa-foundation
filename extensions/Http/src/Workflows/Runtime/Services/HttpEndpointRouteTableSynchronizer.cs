using System.Diagnostics;
using Elsa.Http.Core.Routing;
using Elsa.Primitives.Diagnostics;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Http.Services;

/// <inheritdoc />
public sealed class HttpEndpointRouteTableSynchronizer(IRouteTable routeTable, IServiceScopeFactory scopeFactory) : IHttpEndpointRouteTableSynchronizer, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Null until the first load. Read and written only under _gate.
    private IReadOnlyList<HttpRoute>? _loaded;

    public async ValueTask<bool> ConvergeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var routes = await scope.ServiceProvider.GetRequiredService<IHttpEndpointRoutesResolver>().ResolveAsync(cancellationToken);
            if (_loaded is not null && routes.SequenceEqual(_loaded))
                return false;

            Load(routes);
            _loaded = routes;
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private void Load(IReadOnlyList<HttpRoute> routes)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = HttpRouteTableTelemetry.FailedOutcome;
        using var activity = ObservationalTelemetryScope.Start(HttpRouteTableTelemetry.GetActivitySource, HttpRouteTableTelemetry.ActivityName);
        activity.SetTag(HttpRouteTableTelemetry.RouteCountTag, routes.Count);
        try
        {
            routeTable.Replace(routes);
            outcome = HttpRouteTableTelemetry.SuccessOutcome;
        }
        catch
        {
            activity.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            activity.SetTag(HttpRouteTableTelemetry.OutcomeTag, outcome);
            var tags = new TagList { { HttpRouteTableTelemetry.OutcomeTag, outcome } };
            activity.Observe(
                HttpRouteTableTelemetry.GetDuration,
                histogram => histogram.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, tags));
        }
    }
}
