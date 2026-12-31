using Elsa.Actors.Partitions;

namespace Elsa.Actors.Ownership;

/// <summary>
/// One answer to a node's heartbeat, with what it asks of the worker it was handed to
/// (<see cref="HeartbeatAnswers"/> defines the terms and keeps the answer that waits).
/// <para>
/// Its methods read the worker's partitions: a caller holds the lock that guards those.
/// </para>
/// </summary>
/// <param name="Sent">What the worker noted just before the heartbeat was sent.</param>
/// <param name="Listed">The rows the answer lists as this process's: the epoch the store has for each partition.</param>
/// <param name="Sibling">Whether another worker of the same host claims a partition; null when the caller gave none.</param>
internal sealed record HeartbeatAnswer(HeartbeatSent Sent, IReadOnlyDictionary<int, long> Listed, Func<int, bool>? Sibling)
{
    /// <summary>
    /// Whether the answer may ask something of the worker: a partition is pending, or what the answer lists, what
    /// the worker held when the heartbeat was sent and what it holds now are not the same partitions at the same
    /// epochs.
    /// </summary>
    /// <param name="held">What the worker holds now, by partition.</param>
    /// <param name="anyPending">Whether the worker has a pending partition.</param>
    public bool MayAsk(IReadOnlyDictionary<int, HeldPartition> held, bool anyPending) =>
        // The first comparison of counts follows from the comparisons after it, as the partitions held at a send are distinct.
        anyPending || Listed.Count != held.Count || Sent.Held.Count != held.Count
        || Listed.Any(row => !HeldAt(held, row.Key, row.Value))
        || Sent.Held.Any(fence => Listed.GetValueOrDefault(fence.Partition, -1) != fence.Epoch);

    /// <summary>
    /// The partitions this answer says the worker lost: each one the worker held when the heartbeat was sent that the
    /// answer omits or lists at another epoch, and that the worker still holds at the epoch of the send. A partition
    /// the worker stood down or took again since the send is not among them.
    /// </summary>
    /// <param name="held">What the worker holds now, by partition.</param>
    public IReadOnlySet<int> Lost(IReadOnlyDictionary<int, HeldPartition> held) =>
        Sent.Held.Where(fence => (!Listed.TryGetValue(fence.Partition, out var epoch) || epoch != fence.Epoch)
            && HeldAt(held, fence.Partition, fence.Epoch)).Select(fence => fence.Partition).ToHashSet();

    /// <summary>
    /// What the answer asks of the worker now. The Worker calls it for the answer it took, in the period of ownership
    /// the heartbeat was sent in.
    /// <para>
    /// Rows are released only when no take of this worker ran between the send and now, since the answer may list
    /// the epochs of a take before the worker knows them. A partition that this judgement retires and that the
    /// answer lists at another epoch is released too.
    /// </para>
    /// </summary>
    /// <param name="pending">The worker's pending partitions, each with its epoch.</param>
    /// <param name="held">What the worker holds now, by partition.</param>
    /// <param name="taking">Whether a take of this worker is in flight.</param>
    /// <param name="takesStarted">How many takes this worker has started.</param>
    /// <param name="flaws">The simulation's mutation switches. Three of them each switch one rule of the judgement off.</param>
    public HeartbeatJudgement Judge(IReadOnlyDictionary<int, long> pending, IReadOnlyDictionary<int, HeldPartition> held,
        bool taking, long takesStarted, Flaw flaws)
    {
        List<int> retake = [];
        HashSet<int> retired = [];
        foreach (var (partition, epoch) in pending)
            if (Listed.GetValueOrDefault(partition, -1) == epoch) retake.Add(partition);
            // Only a claim that was already pending when the heartbeat was sent: a later take may have made the
            // partition pending at a new epoch while the heartbeat or its judgement was waiting.
            else if (Sent.PendingAtSend?.GetValueOrDefault(partition, -1) == epoch) retired.Add(partition);

        List<PartitionFence> release = [];
        if ((flaws & Flaw.KeepUnheldRows) == 0
            && ((flaws & Flaw.ReleaseDuringTake) != 0 || !Sent.Taking && !taking && Sent.Takes == takesStarted))
            release = [.. Listed.Where(row => !HeldAt(held, row.Key, row.Value) && !(pending.ContainsKey(row.Key) && !retired.Contains(row.Key)))
                .Select(row => new PartitionFence(row.Key, row.Value, 0))];

        return new(retake, retired, release, (flaws & Flaw.HeartbeatIgnoresAnswer) != 0 ? [] : Lost(held));
    }

    private static bool HeldAt(IReadOnlyDictionary<int, HeldPartition> held, int partition, long epoch) =>
        held.TryGetValue(partition, out var mine) && mine.Epoch == epoch;
}
