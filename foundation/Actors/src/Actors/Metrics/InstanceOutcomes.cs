using System.Diagnostics.Metrics;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Metrics;

/// <summary>Counts the instances that a turn on this host ended or parked.</summary>
internal sealed class InstanceOutcomes
{
    private long _finished, _faulted, _cancelled, _parked;

    internal InstanceOutcomes(Meter meter) => meter.CreateObservableCounter("elsa.engine.instance.outcomes", Observe, "{instance}",
        "Instances that ended (finished, faulted or cancelled), or that stopped at an error and wait for an operator (parked).");

    /// <summary>Counts the instance of a turn, once its commit has landed and before its slot follows it.</summary>
    internal void Landed(TurnOutcome turn)
    {
        if (turn.Delete) return;
        if (turn.OpensPark)
        {
            Interlocked.Increment(ref _parked);
            return;
        }
        // An instance that ended in memory has no row.
        var status = turn.Row?.Status ?? turn.Status;
        if (status == turn.Slot?.CurrentRow?.Status) return;
        switch (status)
        {
            case InstanceStatus.Finished: Interlocked.Increment(ref _finished); break;
            case InstanceStatus.Faulted: Interlocked.Increment(ref _faulted); break;
            case InstanceStatus.Cancelled: Interlocked.Increment(ref _cancelled); break;
        }
    }

    private Measurement<long>[] Observe() =>
    [
        new(Interlocked.Read(ref _finished), Outcome("finished")), new(Interlocked.Read(ref _faulted), Outcome("faulted")),
        new(Interlocked.Read(ref _cancelled), Outcome("cancelled")), new(Interlocked.Read(ref _parked), Outcome("parked"))
    ];

    private static KeyValuePair<string, object?> Outcome(string outcome) => new("outcome", outcome);
}
