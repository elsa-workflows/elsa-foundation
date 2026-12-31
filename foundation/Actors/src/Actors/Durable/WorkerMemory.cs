using Elsa.Actors.Storage;
using Elsa.Actors.Inbox;
using Elsa.Actors.Instances;
using Elsa.Actors.Jobs;
using Elsa.Actors.Ownership;
using Elsa.Actors.Partitions;
using Elsa.Actors.Starts;

namespace Elsa.Actors.Durable;

/// <summary>
/// What a <see cref="Worker"/> holds for one period of ownership: its partitions, the messages it read, the instances
/// it has in memory, the turns that wait for a commit, and how far its pass is. Losing ownership replaces the whole object
/// with an empty one (<c>Worker.Reset</c>), so a reset cannot forget a field, and a field that must outlive ownership
/// does not belong here. Handing over some partitions is not a reset: <c>Worker.Drop</c> removes what belonged to
/// them by hand.
/// <para>
/// It is a plain holder: the Worker reads and writes every field, each under the lock it had as a field of the
/// Worker. A part with rules of its own, such as <see cref="PollProgress"/>, is a field here and is replaced with it.
/// The <see cref="JobHandover"/> is the one part with a lock of its own, because a job may publish to it from
/// another thread. Only the Worker has a reference to the memory, and reads that reference again at each use, so
/// what runs after a reset meets the new memory. Two things are kept on purpose. A job keeps the handover of the
/// period it began in over its whole run, and hands its result to it; the Worker no longer receives from that
/// handover once the period has ended. And the check of job deadlines (<c>Worker.ExpireTimedJobs</c>) takes the
/// handover and the timed jobs from one read of the memory, so that a handover checks the jobs of its own period.
/// </para>
/// </summary>
internal sealed class WorkerMemory(IReadOnlyDictionary<string, int> turnWeights, Flaw flaws, Func<long> clock, Func<long> nextObservation)
{
    // ---- ownership ----
    public readonly SortedDictionary<int, HeldPartition> Held = [];
    public bool Releasing;

    // ---- the messages held, and how far the poll is ----
    public readonly HeldDeliveries Deliveries = new();
    public readonly HashSet<InboxKey> Cancelling = [];        // tickets of jobs cancelled by a commit in flight
    public readonly PollProgress Poll = new(flaws);
    public bool Meeting;

    // ---- the instances in memory ----
    public readonly InstanceCache Instances = new(flaws);
    public bool Loading;

    // ---- turns and their commit ----
    public readonly PassTurnSchedule PassTurns = new(turnWeights);
    public readonly List<TurnOutcome> CommitQueue = [];
    public bool Flushing;

    // ---- jobs ----
    // Each period of ownership has its own handover. A job that outlives a reset can only publish to its old one.
    public readonly JobHandover JobHandover = new(clock, nextObservation);
    public readonly HashSet<Delivery> SchedulerRetries = [];
    public int JobsDeferredByCancellation;
    public bool JobsWaitingForTrial, JobsWaitingForTerminate, DeferredJobEligibility;

    public readonly List<Delivery> HandedInResults = [];

    // ---- starts handed over in memory ----
    public readonly Queue<QueuedInlineRoot> QueuedInlineRoots = new(); // protected by the Worker's turn lock with their pending receipts
    public readonly Dictionary<string, PendingInlineRoot> PendingInlineRoots = new(StringComparer.Ordinal);
    public long PendingInlineRootBytes;
}
