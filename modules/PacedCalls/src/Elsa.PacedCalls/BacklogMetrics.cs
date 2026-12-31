using System.Diagnostics.Metrics;
using Elsa.PacedCalls.Core;

namespace Elsa.PacedCalls;

/// <summary>Measures what waits for each endpoint. Every host measures the same shared backlog, so the values of hosts don't add up.</summary>
internal sealed class BacklogMetrics : IDisposable
{
    private readonly Meter _meter = new("Elsa.PacedCalls");
    private readonly Instrument _waiting;
    private volatile IReadOnlyList<EndpointBacklog> _endpoints = [];

    public BacklogMetrics(TimeProvider time)
    {
        _waiting = Gauge("elsa.paced_calls.waiting", "{call}", "Calls that wait to be sent.", endpoint => endpoint.Waiting);
        Gauge("elsa.paced_calls.under_way", "{call}", "Calls that are being sent.", endpoint => endpoint.UnderWay);
        Gauge("elsa.paced_calls.oldest_age", "s", "How long ago the oldest call without a result was handed over.",
            endpoint => endpoint.OldestAt is { } oldest ? Math.Max(0, (time.GetUtcNow() - oldest).TotalSeconds) : 0);
        Gauge("elsa.paced_calls.closed", null, "1 while the endpoint counts as down.", endpoint => endpoint.ClosedAt is null ? 0 : 1);
        Gauge("elsa.paced_calls.paused", null, "1 while a person holds the calls.", endpoint => endpoint.PausedAt is null ? 0 : 1);
    }

    /// <summary>Whether anyone listens, so that a host without monitoring doesn't query the backlog.</summary>
    public bool IsWatched => _waiting.Enabled;

    public void Show(IReadOnlyList<EndpointBacklog> endpoints) => _endpoints = endpoints;

    public void Dispose() => _meter.Dispose();

    private Instrument Gauge(string name, string? unit, string description, Func<EndpointBacklog, double> value) =>
        _meter.CreateObservableGauge(name,
            () => _endpoints.Select(endpoint => new Measurement<double>(value(endpoint), new KeyValuePair<string, object?>("endpoint", endpoint.Endpoint))),
            unit, description);
}
