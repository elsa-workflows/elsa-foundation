using System.Collections.Concurrent;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Jobs;
using Elsa.Workflows.Engine.Ownership;
using Elsa.Workflows.Engine.Starts;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>
/// What a <see cref="Worker"/> holds for one period of ownership: its partitions, the messages it read, the workflows
/// it loaded, the turns that wait for a commit, and how far its pass is. Losing ownership replaces the whole object
/// with an empty one (<c>Worker.Reset</c>), so a reset cannot forget a field, and a field that must outlive ownership
/// does not belong here. Handing over some partitions is not a reset: <c>Worker.Drop</c> removes what belonged to
/// them by hand.
/// <para>
/// It is a plain holder: the Worker reads and writes every field, each under the lock it had as a field of the
/// Worker. Only the Worker has a reference to it, and reads that reference again at each use, so what runs after a
/// reset meets the new memory. The one thing kept across an await on purpose is the job queue: a job hands its
/// result to the queue of the period it began in, which no pass reads after that period has ended.
/// </para>
/// </summary>
internal sealed class WorkerMemory(IReadOnlyDictionary<string, int> turnWeights)
{
    // ---- ownership ----
    public readonly SortedDictionary<int, HeldPartition> Held = [];
    public bool Releasing;

    // ---- the messages held, the timers and meetings among them, and how far the poll is ----
    public readonly Dictionary<InboxKey, Delivery> Items = [];    // every message held, by id
    public readonly HashSet<Delivery> TimedJobs = [];
    public readonly List<Delivery> Meets = [];
    public readonly HashSet<Delivery> ExhaustedCatchUps = [];
    public readonly HashSet<InboxKey> Cancelling = [];        // tickets of jobs cancelled by a commit in flight
    public readonly HashSet<string> RetiredRootsDuringPoll = new(StringComparer.Ordinal);   // also roots a recover reset; the in-flight poll's rows for them are dropped
    public readonly HashSet<InboxKey> Consumed = [];          // while a poll is in flight
    public readonly Dictionary<InboxKey, int> Behind = [];    // own rows written while catching up, not yet polled, with their partition
    public bool Polling, Meeting, CaughtUp;

    // ---- the workflows loaded ----
    public readonly Dictionary<string, Slot> Slots = new(StringComparer.Ordinal);
    public readonly Dictionary<string, string> Aliases = new(StringComparer.Ordinal);
    public bool Loading, AliasesChangedDuringLoad, RetryAliases;

    // ---- turns and their commit ----
    public readonly PassTurnSchedule PassTurns = new(turnWeights);
    public readonly List<TurnOutcome> CommitQueue = [];
    public bool Flushing;

    // ---- jobs ----
    // Each period of ownership has its own handoff. A callback that outlives a reset can only post to its old queue.
    public readonly ConcurrentQueue<JobPublication> JobPublications = new();
    public readonly HashSet<Delivery> SchedulerRetries = [];
    public int JobsDeferredByCancellation;
    public bool JobsWaitingForTrial, JobsWaitingForTerminate, DeferredJobEligibility;

    // ---- starts handed over in memory ----
    public readonly Queue<QueuedInlineRoot> QueuedInlineRoots = new(); // protected by the Worker's turn lock with their pending receipts
    public readonly Dictionary<string, PendingInlineRoot> PendingInlineRoots = new(StringComparer.Ordinal);
    public long PendingInlineRootBytes;
}
