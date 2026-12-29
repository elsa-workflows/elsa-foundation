using System.Collections.Immutable;
using Elsa.Actors.Addressing;

namespace Elsa.Workflows.Engine.Partitions;

/// <summary>
/// The database has a fixed number of virtual partitions, and an actor's address embeds its virtual partition
/// ("1007/order-17"): the same <see cref="InstanceRef.Spread"/>, so placement is stable and nothing is ever rehashed.
/// Each virtual partition has its own fence row, epoch, position and journal, and a node owns a set of them, which may
/// be scattered: a rebalance moves as few as possible.
/// </summary>
internal static class VirtualPartitions
{
    /// <summary>The two counts the simulation runs at.</summary>
    public const int Small = 1024, Large = 4096;

    /// <summary>The owner's choice (16 November): 1,024 virtual partitions.</summary>
    public const int Provisional = Small;

    /// <summary>The virtual partition of a name: a pure function of the name and the count, never of the nodes.</summary>
    public static int Of(string name, int count) => InstanceRef.Spread(name, count);

    /// <summary>
    /// The fair share as ranges: <paramref name="nodes"/> contiguous ranges that cover <c>[0, count)</c>, the first
    /// <c>count mod nodes</c> one longer. The same on every node for the same count and node count.
    /// </summary>
    public static ImmutableArray<VpRange> FairRanges(int count, int nodes)
    {
        if (count <= 0 || nodes <= 0) throw new ArgumentOutOfRangeException(nameof(nodes));
        var (share, extra) = Math.DivRem(count, nodes);
        var ranges = ImmutableArray.CreateBuilder<VpRange>(nodes);
        for (int node = 0, lo = 0; node < nodes && lo < count; node++)
        {
            var hi = lo + share + (node < extra ? 1 : 0);
            ranges.Add(new VpRange(lo, hi));
            lo = hi;
        }
        return ranges.ToImmutable();
    }
}

/// <summary>A closed-open range of virtual partitions <c>[Lo, Hi)</c>.</summary>
internal readonly record struct VpRange(int Lo, int Hi)
{
    public int Count => Hi - Lo;
    public bool Contains(int vp) => vp >= Lo && vp < Hi;

    public override string ToString() => $"[{Lo}, {Hi})";
}
