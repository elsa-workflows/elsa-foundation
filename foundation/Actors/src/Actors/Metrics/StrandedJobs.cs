using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Metrics;

/// <summary>The jobs of worker pools that stand still, added up over the watches of this process. Every shell has its own.</summary>
internal sealed class StrandedJobs
{
    private readonly ConcurrentDictionary<JobQueueWatch, byte> _watches = new();

    internal StrandedJobs(Meter meter) => EngineMetrics.Publish(() => meter.CreateObservableGauge("elsa.engine.jobs.stranded", Observe, "{job}",
        "Jobs that wait in a worker pool that this host is not in, while none has run there for a minute."));

    internal void Add(JobQueueWatch watch) => _watches.TryAdd(watch, 0);
    internal void Remove(JobQueueWatch watch) => _watches.TryRemove(watch, out _);

    private IEnumerable<Measurement<long>> Observe() =>
        from watch in _watches.Keys
        from pool in watch.Stranded
        group (long)pool.Jobs by pool.Name into pool
        select new Measurement<long>(pool.Sum(), new KeyValuePair<string, object?>("pool", pool.Key));
}
