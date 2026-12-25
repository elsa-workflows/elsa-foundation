using System.Diagnostics;
using System.Diagnostics.Metrics;
using Elsa.Http.Core.Routing;
using Elsa.Workflows.Runtime.Http.Contracts;
using Elsa.Workflows.Runtime.Http.Services;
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
    public async Task StaticInstrumentPublicationFailureDoesNotFailTheReplacement()
    {
        var synchronizer = Build(new Resolver());

        await synchronizer.ConvergeAsync();

        Assert.Equal(1, HttpRouteStaticTelemetryFailureProbe.FailureCount);
    }

    [Fact]
    public async Task ConvergeAsync_SerializesConcurrentCalls_SecondWaitsForTheFirst()
    {
        // A resolver that blocks inside its first ResolveAsync until the test releases it, and signals when a
        // SECOND call is entered. If the synchronizer serialized correctly, the second ConvergeAsync cannot enter the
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

        var first = synchronizer.ConvergeAsync().AsTask();
        await firstEntered.Task; // The first call is now inside the resolver, holding the lock.

        var second = synchronizer.ConvergeAsync().AsTask();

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
    public async Task ConvergeAsync_PropagatesResolverFailure_AndReleasesTheLock()
    {
        // The resolver throws on the FIRST resolve, then succeeds. The synchronizer must propagate the first failure
        // AND release the lock in its finally — so the second call (on the same instance) runs rather than
        // deadlocking on a lock the failed call never released.
        var calls = 0;
        var synchronizer = Build(new Resolver(() =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                throw new InvalidOperationException("boom");
            return Task.CompletedTask;
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await synchronizer.ConvergeAsync());

        // Would hang here if the lock leaked; the test's own timeout would surface that.
        await synchronizer.ConvergeAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ConvergeAsync_Success_EmitsDurationOutcomeAndRouteCount()
    {
        using var telemetry = new TelemetryCapture();
        var synchronizer = Build(new Resolver("one", "two"));

        await synchronizer.ConvergeAsync();

        telemetry.AssertSingle("success", expectedRouteCount: 2);
    }

    [Fact]
    public async Task ConvergeAsync_RefusedRoutes_EmitsFailedDurationAndRouteCount()
    {
        using var telemetry = new TelemetryCapture();
        var synchronizer = Build(new Resolver("one"), new FakeRouteTable { RefuseNext = true });

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await synchronizer.ConvergeAsync());

        telemetry.AssertSingle("failed", expectedRouteCount: 1);
    }

    [Fact]
    public async Task ConvergeAsync_ThrowingActivityStoppedListenerDoesNotFailTheReplacement()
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

        await synchronizer.ConvergeAsync();

        Assert.Equal(new[] { "one" }, routeTable.RouteTemplates);
        Assert.Same(ambientActivity, Activity.Current);
    }

    private static HttpEndpointRouteTableSynchronizer Build(IHttpEndpointRoutesResolver resolver, IRouteTable? routeTable = null) =>
        Synchronizers.Build(resolver, routeTable ?? new FakeRouteTable());

    private sealed class Resolver(Func<Task<HttpRoute[]>> resolve) : IHttpEndpointRoutesResolver
    {
        public Resolver(Func<Task> onResolve) : this(async () =>
        {
            await onResolve();
            return [];
        })
        {
        }

        public Resolver(params string[] templates) : this(() => Task.FromResult(templates.Select(template => new HttpRoute(template, "GET", "a trigger")).ToArray()))
        {
        }

        public async ValueTask<IReadOnlyList<HttpRoute>> ResolveAsync(CancellationToken cancellationToken = default) => await resolve();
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

        public void AssertSingle(string outcome, int expectedRouteCount)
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
