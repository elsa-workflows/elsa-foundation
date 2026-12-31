namespace Elsa.Actors.Ownership;

/// <summary>
/// The retake after a reset: the partitions a worker takes back at new epochs after it reset its memory, and what
/// it gives up while that retake is in flight.
/// <para>
/// A worker that holds several partitions resets after a refused fence, after a commit whose outcome it does not
/// know, and after a hand-over that could not drop the leaving partitions alone. It holds nothing after the reset.
/// The retake asks the store, in one call, for the partitions it held and still wants, each at the epoch it was
/// held; the store gives back those this node still holds at that epoch, at new epochs. The new epochs fence out a
/// commit from before the reset that lands later. No death is counted: the worker lost only its memory.
/// </para>
/// <para>
/// The reset left the worker nothing to drain or release, so a hand-over or a release of everything while the
/// retake is in flight is recorded here, and the answer says what it means: a partition that was handed over, or
/// every partition after a release of everything, is returned to the store instead of installed. When the call
/// failed, the worker cannot know whether the retake landed, so such a partition is returned at the epoch it was
/// asked for, which the store ignores if the epoch has moved.
/// </para>
/// <para>
/// It lives as long as the Worker: <c>Reset</c> does not touch it. The two resets that a retake follows
/// (<c>FailAsync</c>, <c>HandOverAsync</c>) begin it in the critical section of the reset. Not thread-safe: the
/// Worker calls every member under its turn lock, except that a hand-over reads <see cref="InFlight"/> once more
/// without it.
/// </para>
/// </summary>
internal sealed class RetakeAfterReset
{
    private readonly HashSet<int> _partitions = [];
    private readonly HashSet<int> _givenUp = [];
    private bool _inFlight;
    private bool _allGivenUp;       // set only while a retake is in flight and read only by its answer: the next beginning clears it
    private long _startedAt;

    /// <summary>Whether a retake has begun and is neither answered nor abandoned.</summary>
    public bool InFlight => _inFlight;

    /// <summary>
    /// The partitions of the retake in flight; empty when none is. The worker still claims them when its host
    /// divides a heartbeat's answer.
    /// </summary>
    public IReadOnlyCollection<int> Partitions => _partitions;

    /// <summary>
    /// A retake of these partitions, at least one, begins at <paramref name="now"/> on the worker's monotonic clock,
    /// in milliseconds. One that begins while another is in flight adds its partitions to the other's, counts the
    /// lease from its own beginning, and forgets a release of everything but not a hand-over.
    /// </summary>
    public void Begin(IEnumerable<int> partitions, long now)
    {
        (_inFlight, _allGivenUp, _startedAt) = (true, false, now);
        _partitions.UnionWith(partitions);
    }

    /// <summary>
    /// Whether the retake in flight began a lease or more ago, on the clock and in the unit of <see cref="Begin"/>.
    /// A worker that holds nothing then counts as live for the host's pass gate only if it passed within a lease.
    /// </summary>
    public bool Hangs(long now, long lease) => _inFlight && now - _startedAt >= lease;

    /// <summary>
    /// These partitions are handed over while the retake is in flight: its answer returns those of them it gets, or,
    /// when its call failed, those of them it asked for, instead of installing them.
    /// </summary>
    public void GiveUp(IReadOnlyCollection<int> partitions) => _givenUp.UnionWith(partitions);

    /// <summary>
    /// A release of everything begins while the retake is in flight: its answer returns what it gets, or, when its
    /// call failed, what it asked for, instead of installing it.
    /// </summary>
    public void GiveUpAll() => _allGivenUp = true;

    /// <summary>
    /// The retake ends without its call being made. Nothing is installed or returned, and what was given up while
    /// it was in flight is forgotten.
    /// </summary>
    public void Abandon()
    {
        _inFlight = false;
        _givenUp.Clear();
        _partitions.Clear();
    }

    /// <summary>
    /// The retake's call is over: <paramref name="taken"/> is what the store gave back, or null when the call failed,
    /// and <paramref name="asked"/> is what the call asked for. Returns what to install and what to return to the
    /// store, each in the order of the answer, or of <paramref name="asked"/> when the call failed.
    /// </summary>
    public (List<PartitionFence> Installed, List<PartitionFence> Returning) Answered(
        IReadOnlyList<PartitionFence> asked, IReadOnlyList<PartitionFence>? taken)
    {
        List<PartitionFence> installed = [], returning = [];
        foreach (var fence in taken ?? asked)
            if (_allGivenUp || _givenUp.Contains(fence.Partition)) returning.Add(fence);
            else if (taken is not null) installed.Add(fence);
        _inFlight = false;
        _givenUp.Clear();
        _partitions.Clear();
        return (installed, returning);
    }
}
