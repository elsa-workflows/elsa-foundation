namespace Elsa.Actors.Ownership;

/// <summary>
/// Which answer to a node's heartbeat waits for a worker's next pass
/// (docs/architecture/ownership-and-fencing.md, "The node's heartbeat").
/// <para>
/// A heartbeat renews the node's lease in the store. Its answer lists the rows the store has for this process: the
/// partitions it owns there, each with its epoch, the number of the take that made it the owner. The Worker renews
/// its own deadline as soon as an answer arrives. Whatever else the answer asks waits here, and the Worker's next
/// pass takes it and carries out what it asks (<see cref="HeartbeatAnswer.Judge"/>).
/// </para>
/// <para>
/// Terms. The worker holds a partition while it works for it, at the epoch of its take. It stands a partition down
/// when it stops working for it and drops what it has of it in memory. It releases a row when it tells the store that
/// this process no longer owns the partition at that epoch. A pending partition is one the worker does not hold
/// although this process may own it in the store, kept with the epoch at which it may: the worker stood it down
/// because its own deadline passed, or the reply to a take of it came too late to rely on. A pending partition is
/// retired when it stops being pending without being taken back. A period of ownership, which the Worker counts as
/// a generation, ends when the worker drops everything it has in memory.
/// </para>
/// <para>
/// At most one answer waits: a newer answer judged the same rows again, so it replaces an older one. Answers can
/// arrive out of order, and the time the heartbeat was sent decides which is newer. The answer the Worker took last
/// is kept too, so that a drain round whose judgement failed can put it back.
/// </para>
/// <para>
/// Not thread-safe: the Worker calls every member under its turn lock. The exception is <see cref="AnyWaiting"/>,
/// which any thread may read.
/// </para>
/// </summary>
internal sealed class HeartbeatAnswers
{
    private HeartbeatAnswer? _waiting;
    private HeartbeatAnswer? _taken;                // the last answer Take returned, until it is forgotten or put back
    private long _judgedAt = long.MinValue;         // the latest send time among the answers taken

    /// <summary>Whether an answer waits for <see cref="Take"/>.</summary>
    public bool AnyWaiting => Volatile.Read(ref _waiting) is not null;

    /// <summary>When the heartbeat of the waiting answer was sent, on the worker's monotonic clock; null when none waits.</summary>
    public long? WaitingSentAt => _waiting?.Sent.At;

    /// <summary>
    /// Losses reported for the current generation and epochs. A pass can be canceled after taking the
    /// answer but before giving up a lost partition. A newer waiting answer takes precedence.
    /// </summary>
    public IReadOnlySet<int>? ReportedLosses(long generation, IReadOnlyDictionary<int, HeldPartition> held) =>
        (_waiting ?? _taken) is { } answer && answer.Sent.Generation == generation ? answer.Lost(held) : null;

    /// <summary>
    /// An answer arrived. It waits when it may ask something of the worker (<see cref="HeartbeatAnswer.MayAsk"/>).
    /// Otherwise nothing waits any more, because this answer judged what an older one asked about. An answer sent
    /// before the waiting one, or before one that was already taken, changes nothing.
    /// </summary>
    /// <param name="sent">What the worker noted just before this heartbeat was sent.</param>
    /// <param name="answer">The store's answer to it.</param>
    /// <param name="sibling">Kept with the answer for the Worker, which asks it when it releases rows.</param>
    /// <param name="held">What the worker holds now, by partition.</param>
    /// <param name="anyPending">Whether the worker has a pending partition.</param>
    public void Arrived(HeartbeatSent sent, NodeBeat answer, Func<int, bool>? sibling,
        IReadOnlyDictionary<int, HeldPartition> held, bool anyPending)
    {
        var arrived = new HeartbeatAnswer(sent, answer.Owned.ToDictionary(owned => owned.Partition, owned => owned.Epoch), sibling);
        var asks = arrived.MayAsk(held, anyPending);
        if (sent.At >= _judgedAt && (_waiting is not { } waiting || sent.At >= waiting.Sent.At))
            _waiting = asks ? arrived : null;
    }

    /// <summary>
    /// Takes the waiting answer, or returns null when none waits. From then on an answer sent before this one does
    /// not come to wait.
    /// </summary>
    public HeartbeatAnswer? Take()
    {
        if (_waiting is not { } answer) return null;
        _waiting = null;
        _taken = answer;
        _judgedAt = Math.Max(_judgedAt, answer.Sent.At);        // always the new time: a waiting answer is never older than the last one taken
        return answer;
    }

    /// <summary>Forgets which answer <see cref="Take"/> returned last: <see cref="PutBackTaken"/> then has nothing to put back.</summary>
    public void ForgetTaken() => _taken = null;

    /// <summary>
    /// After a drain round whose judgement failed: returns the last answer <see cref="Take"/> returned, or null when it was forgotten
    /// or put back already, and forgets it. That answer waits again, unless another has come to wait since, which is
    /// the newer of the two.
    /// </summary>
    public HeartbeatAnswer? PutBackTaken()
    {
        var taken = _taken;
        _taken = null;
        if (taken is not null && _waiting is null) _waiting = taken;
        return taken;
    }
}
