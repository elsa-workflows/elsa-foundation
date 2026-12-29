using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;

namespace Elsa.Workflows.Engine.Ownership;

/// <summary>
/// The local lease guard (docs/architecture/decisions.md): one deadline until which this worker may start work without
/// asking the database. A successful reply can arrive arbitrarily late, and the lease was renewed no earlier than when
/// its request began. So the deadline is the latest send time plus the lease, over the heartbeats and takes whose
/// reply arrived before their own send time plus the lease, even if the lease in the database has more time. A worker
/// that holds partitions does not count a request it sent once the deadline had passed. No read is needed to stop.
/// <para>
/// It holds two numbers for the life of the worker: the deadline, and the latest period of ownership in which the
/// deadline was seen passed. A period of ownership is what the Worker counts as a generation: a reset starts the next.
/// The Worker moves the deadline only under its turn lock. The deadline is read, and a passed deadline is recorded,
/// also without that lock: by the pass itself, a job, a start handed over in memory and a worker result on its
/// sender's thread. So each is one atomic number that only moves forward. This class never resets the worker: a
/// caller off the turn only records that the deadline has passed, and the worker stands down under its own lock.
/// </para>
/// </summary>
/// <param name="currentGeneration">The worker's current period of ownership. Called on any thread, without a lock.</param>
/// <param name="owns">Whether the worker holds a partition. Called on any thread, without a lock.</param>
internal sealed class LeaseGuard(WorkerOptions options, Func<long> currentGeneration, Func<bool> owns)
{
    private long _safeUntil = long.MinValue;    // on the worker's monotonic clock; none before the first successful take or heartbeat
    private long _expiredGeneration = -1;       // only moves forward

    /// <summary>Whether a period of ownership is still the worker's current one and the guard was not seen expired in it.</summary>
    public bool Current(long generation) =>
        (Has(Flaw.IgnoreJobGeneration) || generation == currentGeneration()) &&
        (Has(Flaw.IgnoreLeaseDeadline) || Volatile.Read(ref _expiredGeneration) != generation);

    /// <summary>
    /// Whether work of a period of ownership may still start. Once the deadline has passed it records that for this
    /// period, so a renewal acknowledged late cannot revive it. <paramref name="ownsAtAdmission"/> is for a caller
    /// that has already established that the worker owns the partition it works for.
    /// </summary>
    public bool MayStartWork(long generation, bool? ownsAtAdmission = null)
    {
        if (!Current(generation) || !(ownsAtAdmission ?? owns())) return false;
        if (Has(Flaw.IgnoreLeaseDeadline)) return true;
        var now = options.Monotonic();
        var deadline = Volatile.Read(ref _safeUntil);
        // Clock callbacks and scheduler delays can overlap a reset and retake of this same Worker. Never combine
        // an old generation with a deadline read from the replacement lease.
        if (!Current(generation) || !(ownsAtAdmission ?? owns())) return false;
        if (now < deadline) return true;
        // A delayed renewal acknowledgement must not revive a generation whose job was already discarded. Off-turn
        // callbacks only latch a number; the worker's own loop performs Reset. Never overwrite a newer generation.
        long seen;
        do
        {
            seen = Volatile.Read(ref _expiredGeneration);
            if (seen >= generation) break;
        } while (Interlocked.CompareExchange(ref _expiredGeneration, generation, seen) != seen);
        return false;
    }

    /// <summary>
    /// Whether this period of ownership is the latest in which <see cref="MayStartWork"/> saw the deadline passed. The
    /// Worker asks it about its current period only.
    /// </summary>
    public bool ExpiredIn(long generation) => Volatile.Read(ref _expiredGeneration) == generation;

    /// <summary>
    /// Moves the deadline to a send time plus the lease, after a successful heartbeat or take. A reply that arrived
    /// after that moment restarts nothing, and the deadline never moves earlier. A request sent after the deadline had
    /// passed extends nothing the worker held: the worker stands down first and starts again
    /// (<paramref name="fresh"/>: a take into empty memory, which starts new ownership).
    /// </summary>
    public void Renew(long sent, bool fresh = false)
    {
        var until = sent + (long)options.Lease.TotalMilliseconds;
        if (options.Monotonic() >= until) return;
        if (!fresh && owns() && DeadlinePassedAt(sent)) return;
        long seen;
        do
        {
            seen = Volatile.Read(ref _safeUntil);
            if (seen >= until) return;
        } while (Interlocked.CompareExchange(ref _safeUntil, until, seen) != seen);
    }

    /// <summary>Whether the deadline had passed at a moment on the worker's monotonic clock.</summary>
    public bool DeadlinePassedAt(long moment) => moment >= Volatile.Read(ref _safeUntil);

    /// <summary>
    /// Whether the reply to a take arrived within a lease of its send time. A heartbeat may have renewed the node while
    /// another owner took these rows, so each take's reply has its own deadline.
    /// </summary>
    public bool ReplyInTime(long started, long received) => received - started < (long)options.Lease.TotalMilliseconds;

    /// <summary>
    /// The milliseconds left until the deadline, or 0 once it has passed. The deadline is read before the clock, so a
    /// renewal that lands between the two is not counted yet.
    /// </summary>
    public long MillisecondsLeft()
    {
        var until = Volatile.Read(ref _safeUntil);
        var now = options.Monotonic();
        return until > now ? until - now : 0;
    }

    private bool Has(Flaw flaw) => (options.Flaws & flaw) != 0;
}
