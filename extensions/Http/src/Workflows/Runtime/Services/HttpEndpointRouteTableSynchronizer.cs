using System.Diagnostics;
using Elsa.Http.Core.Contracts;
using Elsa.Primitives.Diagnostics;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Diagnostics;
using Elsa.Workflows.Runtime.Http.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Runtime.Http.Services;

/// <inheritdoc />
/// <remarks>
/// The fingerprint kept for <see cref="ConvergeAsync"/> describes the rows that were loaded. A failed refresh forgets
/// it, so the next check rebuilds rather than trust a table in an unknown state.
/// </remarks>
public sealed class HttpEndpointRouteTableSynchronizer(IServiceScopeFactory scopeFactory) : IHttpEndpointRouteTableSynchronizer, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Null until a refresh succeeds. Read and written only under _gate.
    private string? _refreshedFingerprint;

    public ValueTask RefreshAsync(CancellationToken cancellationToken = default) =>
        ObserveRefreshAsync(async () =>
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                _refreshedFingerprint = null;
                return await LoadAsync(scope.ServiceProvider, await ResolveAsync(scope.ServiceProvider, cancellationToken));
            }
            finally
            {
                _gate.Release();
            }
        });

    public async ValueTask<bool> ConvergeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var routeSet = await ResolveAsync(scope.ServiceProvider, cancellationToken);
            if (routeSet.Fingerprint == _refreshedFingerprint)
                return false;

            _refreshedFingerprint = null;
            await ObserveRefreshAsync(() => LoadAsync(scope.ServiceProvider, routeSet));
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private static ValueTask<HttpEndpointRouteSet> ResolveAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        services.GetRequiredService<IHttpEndpointRoutesResolver>().ResolveRouteSetAsync(cancellationToken);

    private async Task<int> LoadAsync(IServiceProvider services, HttpEndpointRouteSet routeSet)
    {
        await services.GetRequiredService<IRouteTable>().Refresh(routeSet.Routes);
        _refreshedFingerprint = routeSet.Fingerprint;
        return routeSet.Routes.Count;
    }

    private static async ValueTask ObserveRefreshAsync(Func<Task<int>> refresh)
    {
        var started = Stopwatch.GetTimestamp();
        var outcome = HttpRouteTableTelemetry.SuccessOutcome;
        int? routeCount = null;
        using var activity = ObservationalTelemetryScope.Start(
            HttpRouteTableTelemetry.GetActivitySource,
            HttpRouteTableTelemetry.ActivityName);

        try
        {
            routeCount = await refresh();
        }
        catch (OperationCanceledException)
        {
            outcome = HttpRouteTableTelemetry.CancelledOutcome;
            activity.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        catch (Exception)
        {
            outcome = HttpRouteTableTelemetry.FailedOutcome;
            activity.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        finally
        {
            var tags = new TagList { { HttpRouteTableTelemetry.OutcomeTag, outcome } };
            activity.SetTag(HttpRouteTableTelemetry.OutcomeTag, outcome);
            if (routeCount is not null)
            {
                activity.SetTag(HttpRouteTableTelemetry.RouteCountTag, routeCount.Value);
            }

            activity.Observe(
                HttpRouteTableTelemetry.GetDuration,
                histogram => histogram.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, tags));
        }
    }
}
