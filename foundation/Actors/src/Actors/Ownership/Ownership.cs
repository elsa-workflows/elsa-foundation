using Elsa.Actors.Partitions;

namespace Elsa.Actors.Ownership;

/// <summary>
/// What a heartbeat sees: how many nodes of the ordinary partitions were heard from within the window, and which partitions
/// nobody holds. <paramref name="Rank"/> is this node's place among them in name order, where the membership knows it (0 otherwise);
/// only a test mutation of the balancer reads it.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record ClusterView(int Nodes, IReadOnlyList<int> Free, long Now, int Rank = 0)
{
    private readonly Dictionary<int, int> _nodesOfGroups = [];

    /// <param name="heard">The names of the nodes heard from within the window.</param>
    internal ClusterView(IReadOnlyCollection<string> heard, IReadOnlyList<int> free, long now, int rank = 0)
        : this(heard.Count(node => PartitionGroups.ServedBy(node) == 0), free, now, rank) =>
        _nodesOfGroups = heard.Select(PartitionGroups.ServedBy).Where(group => group > 0).CountBy(group => group).ToDictionary();

    /// <summary>How many nodes that serve <paramref name="group"/> were heard from (<see cref="PartitionGroups"/>).</summary>
    internal int NodesOfGroup(int group) => _nodesOfGroups.GetValueOrDefault(group);
}

/// <summary>The built-in runtime's view of the cluster, kept by the store: a node's heartbeat and the partitions nobody holds.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public interface IMembership
{
    /// <summary>
    /// Say that this node is alive (the <c>node</c> row) and look at the cluster: the nodes heard from within
    /// <paramref name="window"/>, and the partitions that have no owner or whose lease has expired. Liveness only.
    /// Lease renewal runs through the node heartbeat.</summary>
    ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default);
}

[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record Lease(long Epoch, long Position, long Now)
{
    /// <summary>This lease as one entry of an owned set.</summary>
    public PartitionFence For(int partition) => new(partition, Epoch, Position);
}

/// <summary>
/// One virtual partition as its owner holds it (ownership by a set of virtual partitions): the epoch of the take
/// and the position the owner believes the partition is at. Each virtual partition has its own fence row, epoch,
/// position and journal, keyed (virtual partition, position).
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record PartitionFence(int Partition, long Epoch, long Position);

/// <summary>A take of a set: what it got, in ascending partition id, each at its own epoch and position.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record OwnedLease(IReadOnlyList<PartitionFence> Taken, long Now);

/// <summary>A partition the node heartbeat found owned by its node, at the epoch the store has for it.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record OwnedEpoch(int Partition, long Epoch);

/// <summary>
/// The node heartbeat's answer: the partitions this node owns, in ascending id; the database time of the renewal,
/// so the node lease runs until <c>Now</c> plus the lease; and the membership, read after the renewal outside its transaction.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed record NodeBeat(IReadOnlyList<OwnedEpoch> Owned, long Now, ClusterView Cluster);
