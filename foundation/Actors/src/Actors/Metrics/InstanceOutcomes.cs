using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Metrics;

/// <summary>Counts starts, endings and parks on this host, separately for each workload class.</summary>
internal sealed class InstanceOutcomes
{
    private sealed class Counts
    {
        internal long Started, Finished, Faulted, Cancelled, Parked;
    }

    private readonly Counts _ordinary = new();
    private readonly ConcurrentDictionary<string, Counts> _ofClass = new(StringComparer.Ordinal);

    internal InstanceOutcomes(Meter meter)
    {
        EngineMetrics.Publish(() => meter.CreateObservableCounter("elsa.engine.instance.starts", ObserveStarts, "{instance}",
            "Instances whose first turn took effect on this host."));
        EngineMetrics.Publish(() => meter.CreateObservableCounter("elsa.engine.instance.outcomes", Observe, "{instance}",
            "Instances that ended (finished, faulted or cancelled), or that stopped at an error and wait for an operator (parked)."));
    }

    /// <summary>Counts the instance of a turn, once its commit has landed and before its slot follows it.</summary>
    /// <param name="workloadClass">The class of the instance, or null for ordinary work.</param>
    internal void Landed(TurnOutcome turn, string? workloadClass = null)
    {
        var counts = workloadClass is null ? _ordinary : _ofClass.GetOrAdd(workloadClass, static _ => new());
        // Only a creation turn carries a start specification. It may also finish or park.
        if (turn.Spec is not null) Interlocked.Increment(ref counts.Started);
        if (turn.OpensPark)
        {
            Interlocked.Increment(ref counts.Parked);
            return;
        }
        // An instance that ended in memory has no row.
        var status = turn.Row?.Status ?? turn.Status;
        if (status == turn.Slot?.CurrentRow?.Status) return;
        switch (status)
        {
            case InstanceStatus.Finished: Interlocked.Increment(ref counts.Finished); break;
            case InstanceStatus.Faulted: Interlocked.Increment(ref counts.Faulted); break;
            case InstanceStatus.Cancelled: Interlocked.Increment(ref counts.Cancelled); break;
        }
    }

    private IEnumerable<Measurement<long>> ObserveStarts()
    {
        yield return new(Interlocked.Read(ref _ordinary.Started));
        foreach (var (name, counts) in _ofClass)
            yield return new(Interlocked.Read(ref counts.Started), new KeyValuePair<string, object?>(EngineMetrics.WorkloadClass, name));
    }

    private IEnumerable<Measurement<long>> Observe() =>
        _ofClass.SelectMany(named => Observe(named.Value, new KeyValuePair<string, object?>(EngineMetrics.WorkloadClass, named.Key)))
            .Concat(Observe(_ordinary));

    private static Measurement<long>[] Observe(Counts counts, params KeyValuePair<string, object?>[] tags) =>
    [
        new(Interlocked.Read(ref counts.Finished), [Outcome("finished"), .. tags]), new(Interlocked.Read(ref counts.Faulted), [Outcome("faulted"), .. tags]),
        new(Interlocked.Read(ref counts.Cancelled), [Outcome("cancelled"), .. tags]), new(Interlocked.Read(ref counts.Parked), [Outcome("parked"), .. tags])
    ];

    private static KeyValuePair<string, object?> Outcome(string outcome) => new("outcome", outcome);
}
