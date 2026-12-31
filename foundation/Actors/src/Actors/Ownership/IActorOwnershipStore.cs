using System.Diagnostics.CodeAnalysis;

namespace Elsa.Actors.Ownership;

/// <summary>
/// The built-in actor runtime's partition ownership operations. The same store must also fence commits
/// against the epochs and positions it returns here.
/// </summary>
/// <remarks>Experimental in Elsa 4.0. The storage contract may change in a minor release.</remarks>
[Experimental("ELSAEXP001")]
public interface IActorOwnershipStore : IMembership
{
    /// <summary>
    /// Take the partition if it is free, expired or already mine. Every take bumps the epoch. A take from another
    /// owner can only succeed because that owner's lease expired: that is a death, and in the same transaction every
    /// message the dead owner had on trial gets one more attempt. <paramref name="node"/> must be unique per process
    /// start, or a restarted process would look like its predecessor taking again. Under the node lease, "expired" is
    /// the owner's node record, and the take renews its taker.
    /// </summary>
    ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default);

    /// <summary>Give the partition up, if this is still its epoch. A release is not a death.</summary>
    ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default);

    /// <summary>
    /// The node lease ("The partition record" and "The node's heartbeat" in ownership-and-fencing.md). The lease is
    /// the node record, <c>Nodes (Id, SeenAt, LeaseUntil)</c> in database time, and covers every partition its process
    /// owns. A take accepts a free partition, one whose owner's node record is missing or has <c>LeaseUntil</c> before
    /// database time, or a retake by the recorded owner. The take reads the owners' node records with a plain read that
    /// holds nothing, then its transaction writes the taker's own record (<c>SeenAt</c> and <c>LeaseUntil</c>, whatever it takes),
    /// then locks the partition rows in ascending id, each decided by that read; deaths count as before, a missing record
    /// as expired. A retake writes the taker's record the same way, also when it is refused. A caller does not bound its
    /// node lease by a take's or retake's database time (an empty take returns none). A Worker whose guard expired keeps
    /// the partitions it stood down pending and retakes them counting deaths (#4837; the counting retake below). The
    /// commit deadline does not renew the lease. A commit checks and locks every fenced row, even when the batch
    /// has no journal rows. Membership's free partitions are those unowned or whose owner's node
    /// lease has expired. The runtime balances from the cluster last seen by a renewing heartbeat.
    /// One statement or transaction writes this node's
    /// record, <c>SeenAt</c> at database time and <c>LeaseUntil</c> at database time plus <paramref name="lease"/>, then
    /// reads the partitions whose owner is <paramref name="node"/> with their epochs (a read that writes nothing). The
    /// membership reads (the live-node count for <paramref name="window"/> and the free list) run after it, outside any
    /// transaction that holds a node record, as <see cref="IMembership.HeartbeatAsync"/> runs them: a heartbeat never
    /// reads another node record while holding its own. The caller takes its monotonic time just before sending it.
    /// </summary>
    ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This store keeps no node lease.");

    /// <summary>The ordinary partitions, which the database was created with, or null when the store does not say.</summary>
    ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<int?>(null);

    /// <summary>
    /// Take a set of virtual partitions. Each is taken, or left out, exactly as the one-partition take decides for it,
    /// with its own epoch and its own death count; the set need not be contiguous. <c>Now</c> is the store's time when a row was taken; when nothing was, a caller must not read it (every store returns 0).
    /// The caller bounds the node lease by its monotonic send time.
    /// The default takes one at a time, k round trips: if one of them fails, the partitions before it are taken already,
    /// so a failure is an unknown outcome and the caller treats the whole set as it treats a failed take.
    /// </summary>
    async ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        // Report the earliest database time among the landed takes.
        var (taken, now) = (new List<PartitionFence>(), long.MaxValue);
        foreach (var partition in partitions.Distinct().Order())
        {
            if (await TakeAsync(partition, node, lease, cancellationToken) is not { } one) continue;
            taken.Add(one.For(partition));
            now = Math.Min(now, one.Now);
        }
        return new(taken, taken.Count > 0 ? now : 0);
    }

    /// <summary>Give up each of these partitions that is still at its epoch; positions are not compared. The rest of the set is untouched.</summary>
    async ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default)
    {
        foreach (var fence in owned.OrderBy(f => f.Partition)) await ReleaseAsync(fence.Partition, fence.Epoch, cancellationToken);
    }

    /// <summary>
    /// Take partitions again, each only if <paramref name="node"/> still holds it at the epoch of its fence: the take
    /// bumps the epoch and keeps the position. A row that was released (no owner) or taken since, by another node or by
    /// this node elsewhere (another epoch), is left out. After a reset it is no death. A pending partition, retaken after
    /// the guard expired, is one (#4837): with <paramref name="countDeaths"/> every message on trial at the previous epoch
    /// and not done gets one more attempt in the same transaction, as a take from an expired owner counts it. A plain set
    /// take could not do that, since the pending row still names this node as its owner. A store with owned sets implements
    /// it; the default refuses, so a worker drops the partitions and its host takes them as usual.
    /// </summary>
    ValueTask<OwnedLease> RetakeAsync(IReadOnlyCollection<PartitionFence> held, string node, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This store does not retake partitions at their epochs.");
}
