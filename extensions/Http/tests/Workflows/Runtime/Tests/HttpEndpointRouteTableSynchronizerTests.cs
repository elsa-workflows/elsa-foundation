using System.Diagnostics;
using System.Diagnostics.Metrics;
using Elsa.Http.Core.Contracts;
using Elsa.Http.Core.Models;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Models;
using Elsa.Workflows.Runtime.Http.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.Http.Tests;

[Collection(RouteTableTelemetryCollection.Name)]
public sealed class HttpEndpointRouteTableSynchronizerTests
{
    private const string ActivitySourceName = "Elsa.Workflows.Runtime.Http";
    private const string ActivityName = "elsa.http.route_table.refresh";
    private const string DurationInstrumentName = "elsa.http.route_table.refresh.duration";
    private const string OutcomeTag = "elsa.activation.outcome";
    private const string RouteCountTag = "elsa.route.count";

    [Fact]
    public async Task StaticInstrumentPublicationFailureDoesNotFailSuccessfulRefresh()
    {
        var synchronizer = Build(new Resolver());

        await synchronizer.RefreshAsync();

        Assert.Equal(1, HttpRouteStaticTelemetryFailureProbe.FailureCount);
    }

    [Fact]
    public async Task RefreshAsync_SerializesConcurrentRefreshes_SecondWaitsForTheFirst()
    {
        // A resolver that blocks inside its first ResolveRouteSetAsync until the test releases it, and signals when a
        // SECOND call is entered. If the synchronizer serialized correctly, the second RefreshAsync cannot enter the
        // resolver while the first holds the lock — so entered2 must NOT complete until the first is released.
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        var resolver = new Resolver(async () =>
        {
            var call = Interlocked.Increment(ref calls);
            if (call == 1)
            {
                firstEntered.SetResult();
                await releaseFirst.Task;
            }
            else
            {
                secondEntered.SetResult();
            }
        });

        var synchronizer = Build(resolver);

        var first = synchronizer.RefreshAsync().AsTask();
        await firstEntered.Task; // The first refresh is now inside the resolver, holding the lock.

        var second = synchronizer.RefreshAsync().AsTask();

        // The second must be blocked on the lock: give it a real chance to (wrongly) proceed, then assert it hasn't.
        var raced = await Task.WhenAny(secondEntered.Task, Task.Delay(200));
        Assert.NotSame(secondEntered.Task, raced);
        Assert.False(second.IsCompleted);

        // Release the first; the second is now free to run and both complete.
        releaseFirst.SetResult();
        await Task.WhenAll(first, second);
        await secondEntered.Task;
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RefreshAsync_PropagatesResolverFailure_AndReleasesTheLock()
    {
        // The resolver throws on the FIRST resolve, then succeeds. The synchronizer must propagate the first failure
        // AND release the lock in its finally — so the second refresh (on the same instance) runs rather than
        // deadlocking on a lock the failed refresh never released.
        var calls = 0;
        var synchronizer = Build(new Resolver(() =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                throw new InvalidOperationException("boom");
            return Task.CompletedTask;
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await synchronizer.RefreshAsync());

        // Would hang here if the lock leaked; the test's own timeout would surface that.
        await synchronizer.RefreshAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RefreshAsync_Success_EmitsDurationOutcomeAndRouteCount()
    {
        using var telemetry = new TelemetryCapture();
        var synchronizer = Build(new Resolver("one", "two"));

        await synchronizer.RefreshAsync();

        telemetry.AssertSingle("success", expectedRouteCount: 2);
    }

    [Fact]
    public async Task RefreshAsync_Failure_EmitsFailedDurationWithoutRouteCount()
    {
        using var telemetry = new TelemetryCapture();
        var synchronizer = Build(new Resolver((CancellationToken _) => throw new InvalidOperationException("route lookup failed")));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await synchronizer.RefreshAsync());

        telemetry.AssertSingle("failed", expectedRouteCount: null);
    }

    [Fact]
    public async Task RefreshAsync_Cancellation_EmitsCancelledDurationWithoutRouteCount()
    {
        using var cancellation = new CancellationTokenSource();
        using var telemetry = new TelemetryCapture();
        var synchronizer = Build(new Resolver(token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult<HttpRouteData[]>([]);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await synchronizer.RefreshAsync(cancellation.Token));

        telemetry.AssertSingle("cancelled", expectedRouteCount: null);
    }

    [Fact]
    public async Task RefreshAsync_ThrowingActivityStoppedListenerDoesNotFailSuccessfulRefresh()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ActivitySourceName,
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _ => throw new InvalidOperationException("listener failure")
        };
        ActivitySource.AddActivityListener(listener);
        var ambientActivity = Activity.Current;
        var routeTable = new FakeRouteTable();
        var synchronizer = Build(
            new Resolver("one"),
            routeTable);

        await synchronizer.RefreshAsync();

        Assert.Equal(new[] { "one" }, routeTable.RouteTemplates);
        Assert.Same(ambientActivity, Activity.Current);
    }

    private static HttpEndpointRouteTableSynchronizer Build(IHttpEndpointRoutesResolver resolver, IRouteTable? routeTable = null) =>
        Synchronizers.Build(resolver, routeTable ?? new FakeRouteTable());

    private sealed class Resolver(Func<CancellationToken, Task<HttpRouteData[]>> resolve) : IHttpEndpointRoutesResolver
    {
        public Resolver(Func<Task> onResolve) : this(async _ =>
        {
            await onResolve();
            return [];
        })
        {
        }

        public Resolver(params string[] routes) : this(_ => Task.FromResult(routes.Select(route => new HttpRouteData(route)).ToArray()))
        {
        }

        public async ValueTask<HttpEndpointRouteSet> ResolveRouteSetAsync(CancellationToken cancellationToken = default) =>
            new(await resolve(cancellationToken), "fingerprint");
    }

    private sealed class TelemetryCapture : IDisposable
    {
        private readonly List<Activity> _activities = [];
        private readonly List<Measurement> _measurements = [];
        private readonly ActivityListener _activityListener;
        private readonly MeterListener _meterListener;

        public TelemetryCapture()
        {
            _activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == ActivitySourceName,
                Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => _activities.Add(activity)
            };
            ActivitySource.AddActivityListener(_activityListener);

            _meterListener = new MeterListener
            {
                InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter.Name == ActivitySourceName && instrument.Name == DurationInstrumentName)
                        listener.EnableMeasurementEvents(instrument);
                }
            };
            _meterListener.SetMeasurementEventCallback<double>((_, value, tags, _) => _measurements.Add(new(value, tags.ToArray())));
            _meterListener.Start();
        }

        public void AssertSingle(string outcome, int? expectedRouteCount)
        {
            var activity = Assert.Single(_activities, activity => activity.OperationName == ActivityName);
            Assert.Equal(outcome, activity.GetTagItem(OutcomeTag));
            Assert.Equal(expectedRouteCount, activity.GetTagItem(RouteCountTag));
            Assert.All(activity.TagObjects, tag => Assert.Contains(tag.Key, new[] { OutcomeTag, RouteCountTag }));

            var measurement = Assert.Single(_measurements);
            Assert.True(measurement.Value >= 0);
            Assert.Equal(outcome, measurement.Tag(OutcomeTag));
            Assert.Null(measurement.Tag(RouteCountTag));
            Assert.Equal(new[] { OutcomeTag }, measurement.Tags.Select(tag => tag.Key));
        }

        public void Dispose()
        {
            _meterListener.Dispose();
            _activityListener.Dispose();
        }

        private sealed record Measurement(double Value, KeyValuePair<string, object?>[] Tags)
        {
            public object? Tag(string name) => Tags.SingleOrDefault(tag => tag.Key == name).Value;
        }
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RouteTableTelemetryCollection
{
    public const string Name = "Route table telemetry";
}
