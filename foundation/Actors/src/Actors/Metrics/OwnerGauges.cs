using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Metrics;

/// <summary>What the nodes of this process own. A listener reads it itself, so that nothing is measured while nobody looks.</summary>
internal sealed class OwnerGauges
{
    // Weak, because nobody tells when a host is given up.
    private readonly ConditionalWeakTable<DurableHost, object?> _hosts = [];

    internal OwnerGauges(Meter meter)
    {
        EngineMetrics.Publish(() => meter.CreateObservableGauge("elsa.engine.partitions.owned", () => _hosts.Sum(host => host.Key.OwnedPartitions), "{partition}",
            "Partitions that this host owns."));
        EngineMetrics.Publish(() => meter.CreateObservableGauge("elsa.engine.inbox.oldest_age",
            () => _hosts.Select(host => host.Key.OldestReadyWork.TotalSeconds).DefaultIfEmpty().Max(), "s",
            "How long ago this host read the oldest message that it could handle but has not handled yet."));
    }

    internal void Include(DurableHost host) => _hosts.Add(host, null);
}
