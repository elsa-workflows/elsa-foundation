using System.Diagnostics.Metrics;

namespace Elsa.Actors.Metrics;

/// <summary>
/// The metrics of the engine, which the hosts and shells of a process share. What an operator does with them is in
/// <c>docs/monitoring.md</c>.
/// </summary>
internal static class EngineMetrics
{
    /// <summary>The tag of what is measured apart for a workload class, which has a partition group of its own.</summary>
    internal const string WorkloadClass = "workload_class";

    internal static readonly Meter Meter = new("Elsa.Workflows.Engine");
    internal static readonly Lazy<Counter<long>> EventTicketFailures = CreateCounter("elsa.engine.events.ticket_failures", "{attempt}",
        "Number of committed event ticket step failures.");
    internal static readonly Lazy<Counter<long>> CascadePages = CreateCounter("elsa.engine.cascade.pages", "{page}",
        "Number of termination cascade pages committed.");

    internal static readonly WorkMeter Turns = new(Meter, "{turn}", "elsa.engine.turns.active", "Turns in progress.",
        "elsa.engine.turn.duration", "How long a turn took, without its commit.");
    internal static readonly WorkMeter Jobs = new(Meter, "{job}", "elsa.engine.jobs.active", "Background jobs in progress.",
        "elsa.engine.job.duration", "How long one attempt at a background job took, with saving its result.");
    internal static readonly WorkMeter Commits = new(Meter, "{commit}", "elsa.engine.commits.active", "Commits that wait for the database.",
        "elsa.engine.commit.duration", "How long the database took to answer a commit.");

    internal static readonly InstanceOutcomes Outcomes = new(Meter);
    internal static readonly OwnerGauges Owners = new(Meter);
    internal static readonly NodeStates Nodes = new(Meter);
    internal static readonly EventCounter ForcedStops = new(Meter, "elsa.engine.node.forced_stops", "{stop}",
        "Stops that ran out of time, so that another host has to wait for the lease before it can go on with the work.");
    internal static readonly EventCounter MissedHeartbeats = new(Meter, "elsa.engine.heartbeats.missed", "{heartbeat}",
        "Heartbeats that did not renew this host's lease, because the database did not answer or the host itself hangs.");
    internal static readonly EventCounter LeaseTakeovers = new(Meter, "elsa.engine.lease.takeovers", "{partition}",
        "Partitions that this host took from a host whose lease ran out.");

    internal static readonly EventCounter SkippedJobs = new(Meter, "elsa.engine.jobs.skipped", "{job}",
        "Times that this host left a waiting job in the queue because it does not have the job's code.");
    internal static readonly StrandedJobs StrandedJobs = new(Meter);

    internal static Lazy<Counter<long>> CreateCounter(string name, string unit, string description) =>
        new(() => Meter.CreateCounter<long>(name, unit, description), LazyThreadSafetyMode.PublicationOnly);

    internal static Lazy<Gauge<long>> CreateGauge(string name, string unit, string description) =>
        new(() => Meter.CreateGauge<long>(name, unit, description), LazyThreadSafetyMode.PublicationOnly);

    /// <summary>Creates an instrument once, whatever a listener does with it.</summary>
    internal static void Publish(Action create)
    {
        try { create(); }
        catch (Exception)
        {
            // A listener that fails on the new instrument must not fail the static fields above, and with them the engine.
        }
    }

    internal static void Add(Lazy<Counter<long>> counter, long value, params ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        try { counter.Value.Add(value, tags); }
        catch (Exception)
        {
            // MeterListener callbacks run on the committing thread. A telemetry failure must leave the landed answer intact.
        }
    }

    internal static void Record(Lazy<Gauge<long>> gauge, long value, params ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        try { gauge.Value.Record(value, tags); }
        catch (Exception)
        {
            // As for Add: a listener must not fail the pass, the heartbeat or the admission that measured the value.
        }
    }
}
