using System.Diagnostics.Metrics;

namespace Elsa.Actors.Metrics;

/// <summary>
/// Counts something that should rarely happen. It reports 0 until then, because a rule on the increase of a counter that first
/// appears with a 1 misses that first time.
/// </summary>
internal sealed class EventCounter
{
    private long _count;

    internal EventCounter(Meter meter, string name, string unit, string description) =>
        EngineMetrics.Publish(() => meter.CreateObservableCounter(name, () => Count, unit, description));

    internal long Count => Interlocked.Read(ref _count);

    internal void Add(int count = 1) => Interlocked.Add(ref _count, count);
}
