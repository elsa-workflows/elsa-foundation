using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Elsa.Actors.Metrics;

/// <summary>Measures one kind of work: how much of it is in progress, and how long each piece took.</summary>
internal sealed class WorkMeter
{
    // In seconds. The default boundaries of the exporters are meant for milliseconds.
    private static readonly InstrumentAdvice<double> Seconds = new()
        { HistogramBucketBoundaries = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 300] };

    private Histogram<double>? _duration;     // null when a listener failed on it
    private long _active;

    internal WorkMeter(Meter meter, string unit, string activeName, string activeDescription, string durationName, string durationDescription)
    {
        EngineMetrics.Publish(() => meter.CreateObservableUpDownCounter(activeName, () => Active, unit, activeDescription));
        EngineMetrics.Publish(() => _duration = meter.CreateHistogram(durationName, "s", durationDescription, tags: null, Seconds));
    }

    /// <summary>How many pieces are in progress.</summary>
    internal long Active => Interlocked.Read(ref _active);

    /// <summary>Starts to measure a piece of work, which ends when the result is disposed.</summary>
    internal Piece Begin()
    {
        Interlocked.Increment(ref _active);
        return new(this, Stopwatch.GetTimestamp());
    }

    internal readonly struct Piece(WorkMeter meter, long started) : IDisposable
    {
        public void Dispose()
        {
            Interlocked.Decrement(ref meter._active);
            try { meter._duration?.Record(Stopwatch.GetElapsedTime(started).TotalSeconds); }
            catch (Exception)
            {
                // A listener must not fail the work that it measures.
            }
        }
    }
}
