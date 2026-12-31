using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Elsa.PacedCalls.Core;

namespace Elsa.PacedCalls;

/// <summary>
/// Measures what waits for each endpoint. Every host measures the same shared backlog, so the values of hosts don't add up. The shells
/// in one process share one meter, because an exporter drops a metric for good when one of several equal meters is disposed.
/// They show the highest value of an endpoint, because a shell that reloads runs twice for a while and both see the same calls.
/// </summary>
internal sealed class BacklogMetrics : IDisposable
{
    private static readonly ConcurrentDictionary<BacklogMetrics, bool> Shells = new();
    private static readonly Meter Meter = new("Elsa.PacedCalls");
    private static readonly Instrument?[] Gauges =
    [
        Gauge("elsa.paced_calls.waiting", "{call}", "Calls that wait to be sent.", backlog => backlog.Waiting),
        Gauge("elsa.paced_calls.under_way", "{call}", "Calls that are being sent.", backlog => backlog.UnderWay),
        Gauge("elsa.paced_calls.oldest_age", "s", "How long ago the oldest call without a result was handed over.", OldestAge),
        Gauge("elsa.paced_calls.closed", null, "1 while the endpoint counts as down.", backlog => backlog.ClosedAt is null ? 0 : 1),
        Gauge("elsa.paced_calls.paused", null, "1 while a person holds the calls.", backlog => backlog.PausedAt is null ? 0 : 1)
    ];

    private volatile IReadOnlyList<EndpointBacklog> _endpoints = [];

    public BacklogMetrics() => Shells.TryAdd(this, true);

    /// <summary>Whether anyone listens, so that a host without monitoring doesn't query the backlog.</summary>
    public static bool IsWatched => Gauges.Any(gauge => gauge is { Enabled: true });

    public void Show(IReadOnlyList<EndpointBacklog> endpoints) => _endpoints = endpoints;

    public void Dispose() => Shells.TryRemove(this, out _);

    private static double OldestAge(EndpointBacklog backlog) =>
        backlog.OldestAt is { } oldest ? Math.Max(0, (DateTimeOffset.UtcNow - oldest).TotalSeconds) : 0;

    private static Instrument? Gauge(string name, string? unit, string description, Func<EndpointBacklog, double> value)
    {
        try
        {
            return Meter.CreateObservableGauge(name,
                () => Shells.Keys.SelectMany(shell => shell._endpoints).GroupBy(backlog => backlog.Endpoint, StringComparer.Ordinal)
                    .Select(backlogs => new Measurement<double>(backlogs.Max(value), new KeyValuePair<string, object?>("endpoint", backlogs.Key))),
                unit, description);
        }
        catch (Exception)
        {
            // A listener that fails must not keep the module from starting.
            return null;
        }
    }
}
