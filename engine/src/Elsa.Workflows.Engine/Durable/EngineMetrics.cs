using System.Diagnostics.Metrics;

namespace Elsa.Workflows.Engine.Durable;

internal static class EngineMetrics
{
    internal static readonly Meter Meter = new("Elsa.Workflows.Engine");
    internal static readonly Lazy<Counter<long>> EventTicketFailures = CreateCounter("elsa.engine.events.ticket_failures", "{attempt}",
        "Number of committed event ticket step failures.");
    internal static readonly Lazy<Counter<long>> CascadePages = CreateCounter("elsa.engine.cascade.pages", "{page}",
        "Number of termination cascade pages committed.");

    internal static Lazy<Counter<long>> CreateCounter(string name, string unit, string description) =>
        new(() => Meter.CreateCounter<long>(name, unit, description), LazyThreadSafetyMode.PublicationOnly);

    internal static void Add(Lazy<Counter<long>> counter, long value, KeyValuePair<string, object?> tag)
    {
        try { counter.Value.Add(value, tag); }
        catch (Exception)
        {
            // MeterListener callbacks run on the committing thread. A telemetry failure must leave the landed answer intact.
        }
    }

    internal static void Record(Gauge<long> gauge, long value)
    {
        try { gauge.Record(value); }
        catch (Exception)
        {
            // As for Add: a listener must not fail the pass, the heartbeat or the admission that measured the value.
        }
    }
}
