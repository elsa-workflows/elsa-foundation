namespace Elsa.Actors.Ownership;

/// <summary>
/// The partitions a worker claims without holding them, and which of them are given up
/// (docs/architecture/ownership-and-fencing.md, "Liveness follows the Worker's passes").
/// <para>
/// <see cref="HeartbeatAnswers"/> defines what it means that a worker holds a partition and that a partition is
/// pending or retired. A pending partition comes back only through its retake, which counts a death for the
/// messages on trial at its previous epoch. A gain is the take by which a node's worker adds partitions it neither
/// holds nor has pending. While a gain or a retake is in flight, its partitions are being taken. A host with several
/// workers divides a heartbeat's answer by what each claims, and the pending partitions and those being taken are
/// part of that.
/// </para>
/// <para>
/// A partition that is pending or being taken can be given up before the worker holds it: it is handed over, by
/// the host or because a heartbeat's answer says it is lost, or the worker releases everything, which is how it
/// stands down all it holds. The reply to its gain or retake then releases its row instead of installing it. A
/// pending partition that is given up stays pending until its retake is answered or a heartbeat's answer retires
/// it, so a death is still counted where one happened. The mark goes when the host asks for the partition again,
/// when its gain ends, or when its retake is answered. A retired partition keeps the mark; only the reply of a
/// retake of it that is still in flight reads it, and that reply takes it off.
/// </para>
/// <para>
/// Not here: what the take of a worker with fixed partitions claims, which the Worker keeps, and the retake after
/// a reset with what is given up during it (<see cref="RetakeAfterReset"/>).
/// </para>
/// <para>
/// It lives as long as the Worker: a reset leaves all of it. Not thread-safe: the Worker calls every member under
/// its turn lock.
/// </para>
/// </summary>
internal sealed class PartitionClaims
{
    private readonly SortedDictionary<int, long> _pending = [];
    private readonly HashSet<int> _givenUp = [];
    private int[] _beingTaken = [];
    private bool _coldGain;

    /// <summary>
    /// The pending partitions, each with the epoch at which this process may own it, by partition. A view of the
    /// claims as they change: a caller that keeps it copies it.
    /// </summary>
    public IReadOnlyDictionary<int, long> Pending => _pending;

    /// <summary>The partitions of the gain or retake in flight; empty when none is.</summary>
    public IReadOnlyCollection<int> BeingTaken => _beingTaken;

    /// <summary>
    /// Whether the gain in flight began while the worker held nothing and nothing was pending. The host's pass gate
    /// counts a worker that holds nothing as live during such a gain, so a first take gets its lease window.
    /// </summary>
    public bool ColdGain => _coldGain;

    // ---- asked for, given up ----

    /// <summary>
    /// The host asks for these partitions: none of them is given up any longer. Returns the pending ones among them,
    /// in the order asked, which come back only through their retake.
    /// </summary>
    public int[] AskedFor(IReadOnlyList<int> partitions)
    {
        _givenUp.ExceptWith(partitions);
        return [.. partitions.Where(_pending.ContainsKey)];
    }

    /// <summary>These partitions are handed over: the ones that are pending or being taken are given up.</summary>
    public void GiveUp(IReadOnlyCollection<int> partitions)
    {
        foreach (var partition in partitions)
            if (_beingTaken.Contains(partition) || _pending.ContainsKey(partition)) _givenUp.Add(partition);
    }

    /// <summary>A release of everything begins: every partition that is pending or being taken is given up.</summary>
    public void GiveUpAll()
    {
        _givenUp.UnionWith(_beingTaken);
        _givenUp.UnionWith(_pending.Keys);
    }

    /// <summary>The pending partitions that are given up, by partition.</summary>
    public List<int> PendingGivenUp() => [.. _pending.Keys.Where(_givenUp.Contains)];

    // ---- pending ----

    /// <summary>
    /// The worker's deadline passed and it stands down the partitions it held: they are pending at the epochs it
    /// held them. <paramref name="givingUp"/> says of each whether the worker was giving it up at that moment, by a
    /// release of everything or a hand-over: such a partition is given up.
    /// </summary>
    public void StoodDown(IReadOnlyList<PartitionFence> held, Func<int, bool> givingUp)
    {
        foreach (var fence in held)
        {
            _pending[fence.Partition] = fence.Epoch;
            if (givingUp(fence.Partition)) _givenUp.Add(fence.Partition);
        }
    }

    /// <summary>The reply to a take came too late to rely on: what it took is pending at the new epochs.</summary>
    public void AnsweredLate(IReadOnlyList<PartitionFence> taken)
    {
        foreach (var fence in taken) _pending[fence.Partition] = fence.Epoch;
    }

    /// <summary>A heartbeat's answer retired these pending partitions.</summary>
    public void Retire(IEnumerable<int> partitions)
    {
        foreach (var partition in partitions) _pending.Remove(partition);
    }

    // ---- a gain ----

    /// <summary>A gain of these partitions begins. <paramref name="holdsAny"/>: whether the worker holds a partition.</summary>
    public void BeginGain(int[] partitions, bool holdsAny)
    {
        _beingTaken = partitions;
        _coldGain = !holdsAny && _pending.Count == 0;
    }

    /// <summary>
    /// The store answered the gain in flight with the partitions it took. <paramref name="current"/>: the worker is
    /// still in the period of ownership the take began in, and neither releases everything nor retakes after a reset.
    /// <paramref name="timely"/>: the reply came in time to rely on.
    /// <para>
    /// A partition that was given up meanwhile, or any partition when the worker is not current, is returned: the
    /// Worker releases its row at the new epoch. Otherwise a timely reply installs the partition, and a late one
    /// leaves it pending at the new epoch, until a heartbeat's answer confirms that epoch.
    /// </para>
    /// </summary>
    public (List<PartitionFence> Installed, List<PartitionFence> Returning) GainAnswered(
        IReadOnlyList<PartitionFence> taken, bool current, bool timely)
    {
        List<PartitionFence> installed = [], returning = [];
        foreach (var fence in taken)
        {
            if (!current || _givenUp.Contains(fence.Partition)) returning.Add(fence);
            else if (timely) installed.Add(fence);
            else _pending[fence.Partition] = fence.Epoch;
        }
        return (installed, returning);
    }

    /// <summary>The gain in flight ended, answered or not. None of its partitions is given up any longer.</summary>
    public void EndGain()
    {
        _coldGain = false;
        _givenUp.ExceptWith(_beingTaken);
        _beingTaken = [];
    }

    // ---- a retake of pending partitions ----

    /// <summary>
    /// A retake begins for the pending partitions among these that the worker does not hold. Returns them in the
    /// order given, each at its pending epoch, for the store. When there is none, no retake begins.
    /// </summary>
    public List<PartitionFence> BeginRetake(IReadOnlyList<int> partitions, IReadOnlyDictionary<int, HeldPartition> held)
    {
        List<PartitionFence> asked = [];
        foreach (var partition in partitions)
            if (_pending.TryGetValue(partition, out var epoch) && !held.ContainsKey(partition)) asked.Add(new(partition, epoch, 0));
        if (asked.Count > 0) _beingTaken = [.. asked.Select(fence => fence.Partition)];
        return asked;
    }

    /// <summary>
    /// The store answered the retake in flight, which asked for <paramref name="asked"/> (<see cref="BeginRetake"/>),
    /// with the partitions it took. None of those asked for is pending at its old epoch any longer: one the store
    /// refused is not this process's. What was taken goes the way of a gain's reply (<see cref="GainAnswered"/>, also
    /// for the two conditions). After that none of the retake's partitions is given up any longer.
    /// </summary>
    public (List<PartitionFence> Installed, List<PartitionFence> Returning) RetakeAnswered(
        IReadOnlyList<PartitionFence> asked, IReadOnlyList<PartitionFence> taken, bool current, bool timely)
    {
        foreach (var fence in asked) _pending.Remove(fence.Partition);
        var outcome = GainAnswered(taken, current, timely);
        _givenUp.ExceptWith(_beingTaken);
        return outcome;
    }

    /// <summary>
    /// The retake in flight ended. When it was not answered its partitions stay pending, and given up if they were,
    /// for the next retake.
    /// </summary>
    public void EndRetake() => _beingTaken = [];
}
