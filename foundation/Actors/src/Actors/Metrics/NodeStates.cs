using System.Diagnostics.Metrics;

namespace Elsa.Actors.Metrics;

/// <summary>Counts the nodes of this process that take work, and those that stop and finish what they started.</summary>
internal sealed class NodeStates
{
    private long _running, _stopping;

    internal NodeStates(Meter meter) => EngineMetrics.Publish(() => meter.CreateObservableUpDownCounter("elsa.engine.nodes", Observe, "{node}",
        "Nodes of this host, by whether they run or stop."));

    internal long Running => Interlocked.Read(ref _running);
    internal long Ending => Interlocked.Read(ref _stopping);

    internal void Started() => Interlocked.Increment(ref _running);

    internal void Stopping()
    {
        Interlocked.Decrement(ref _running);
        Interlocked.Increment(ref _stopping);
    }

    internal void Stopped() => Interlocked.Decrement(ref _stopping);

    private Measurement<long>[] Observe() =>
        [new(Running, State("running")), new(Ending, State("stopping"))];

    private static KeyValuePair<string, object?> State(string state) => new("state", state);
}
