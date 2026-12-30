using Elsa.Actors.Addressing;
using Elsa.Actors.Partitions;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

internal sealed record WorkerOptions
{
    /// <summary>The owner's default of 12 November: 10 s. A takeover waits for it to run out, so failover takes about one lease.</summary>
    public TimeSpan Lease { get; init; } = Defaults.Lease;
    public TimeSpan Horizon { get; init; } = TimeSpan.FromSeconds(10);
    internal Action? BeforeTimedJobCutoff { get; init; }
    internal Action? AfterTimedJobCutoff { get; init; }
    public int PollLimit { get; init; } = 500;
    public int MaxBatch { get; init; } = 500;
    public int PassTurnBudget { get; init; } = 500;
    public IReadOnlyDictionary<string, int>? TenantTurnWeights { get; init; }
    internal BacklogOptions? Backlog { get; init; }

    /// <summary>
    /// How many idle instances are kept in memory, per Worker. Above it the least recently used are dropped, and loaded by
    /// key again when a message comes. It saves a read of the row when a waiting instance gets its next message (a timer,
    /// an event, a reply). 4,096 instances is a few tens of megabytes.
    /// </summary>
    public int MaxInstances { get; init; } = 4096;

    /// <summary>
    /// How many idle instances that have ended are kept in memory, per Worker, within <see cref="MaxInstances"/>. An
    /// instance counts once its last commit has landed and nothing waits on it (no input, no caller). Above it
    /// the ones that ended longest ago are dropped. An ended instance takes no more turns, so keeping it only answers a message
    /// that comes shortly after the end (a late input, a duplicate start, a job or publication settling its last step)
    /// without a read. This bound is what keeps a host's memory flat whatever the number of runs.
    /// </summary>
    public int MaxEndedInstances { get; init; } = 256;

    /// <summary>
    /// Decision 4: how long an Ephemeral instance may wait in memory, unwritten, for its own short timers and jobs, when
    /// its start spec does not say (an HTTP route says: its timeout). Past it the instance is written.
    /// </summary>
    public TimeSpan ShortWait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How many partitions the database has: needed to place a child in another one.</summary>
    public int Partitions { get; init; } = 1;
    /// <summary>How many owners may be lost with a message on trial before it is parked.</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>
    /// How many suspects are tried together at first; the group halves with every attempt. 1 tries them one at a time,
    /// which is exact and slow. A larger group recovers a backlog faster and needs MaxAttempts above its base-2 logarithm.
    /// </summary>
    public int TrialGroup { get; init; } = 1;

    /// <summary>Shared by the workers of one process: a death kills all of them, so a trial must be alone in the process.</summary>
    public TrialGate? Gate { get; init; }

    /// <summary>Where live output goes: to callers on this process, or over the runtime's transport to other nodes.</summary>
    public IReplyTransport? Transport { get; init; }

    /// <summary>
    /// The host's monotonic clock in milliseconds. Only differences are used: the database tells the time. The default
    /// is the one clock the engine names, for hosts that pass none; the simulation always passes its own.
    /// </summary>
    public Func<long> Monotonic { get; init; } = static () => Environment.TickCount64;

    public Func<long>? WallClock { get; init; }     // read only under Flaw.WallClockTimers
    public Flaw Flaws { get; init; }

    /// <summary>Called when an instance is kept in memory, unwritten (decision 4), with its revision there. For tests.</summary>
    public Action<string, long>? OnKeptInMemory { get; init; }

    /// <summary>Called when an instance held in memory leaves it without a row, with the status it left with. For tests.</summary>
    public Action<string, InstanceStatus?>? OnLeftMemory { get; init; }

    /// <summary>
    /// Where a background job's body runs. Null (the default): it starts inline, in the pass that started it, as the
    /// simulation needs. A host whose passes run on a scheduler of their own sets another, so that a long or blocking job
    /// does not hold them up. Completed drivers hand their outcomes back to the owner, which alone publishes them into its
    /// inbox. The owner of stored workflows never runs a job: the job workers do.
    /// </summary>
    public TaskScheduler? JobScheduler { get; init; }
    internal TimeSpan? ParkCatchUpTimeout { get; init; }

    /// <summary>For tests: the destination, actual emitted carrier, turn revision and its release disposition.</summary>
    public Action<string, Reply, long, ReplyRelease>? OnEmittedReply { get; init; }

    /// <summary>For tests: associate a proposed physical checkpoint with the model state used by this activation.</summary>
    public Action<TurnCommit, object?, Message?>? OnPreparedCheckpoint { get; init; }

    /// <summary>For tests: the actual host refusal carrier sent to its request.</summary>
    public Action<string, Reply, Message>? OnCreationRefused { get; init; }
    public InMemoryStore.LifecycleObservation? Lifecycle { get; init; }

    /// <summary>Called when a turn starts, with the worker's idea of database time. For tests.</summary>
    public Action<InstanceRef, IReadOnlyList<Message>, long>? OnTurn { get; init; }
    /// <summary>Original stored metadata when a newly polled delivery is held; for the simulation's history oracle.</summary>
    public Action<Stored>? OnObservedDelivery { get; init; }
    /// <summary>A job dispatch or result observed an expired local window; for deterministic witnesses.</summary>
    public Action? OnExpiredJob { get; init; }
    /// <summary>Called inside the scheduler just before the job's generation/deadline check; for deterministic witnesses.</summary>
    public Action? BeforeScheduledJobCheck { get; init; }
    internal Action? AfterJobPublication { get; init; }
    /// <summary>Told after a landed commit which partitions got messages this Worker does not track. It is a best-effort
    /// hint to their owners, runs inline and must not block.</summary>
    internal Action<IEnumerable<int>>? WakeInboxes { get; init; }
    /// <summary>A store error a drain round retried (transient, unknown or a missed Park deadline), for the host to
    /// report: a drain that keeps failing so and then runs into its deadline shows its cause. It runs inline and must not block.</summary>
    internal Action<StoreException>? OnDrainStoreError { get; init; }
    /// <summary>
    /// Told how long the owner worked since it last told, and how many stored starts it began in that time: when a commit that began
    /// some lands, and when a pass ends. A commit that lands outside a pass tells of its starts without time. A start that was
    /// tried before is left out. It runs inline, between a commit that landed and the owner's use of it, and must neither block
    /// nor throw.
    /// </summary>
    internal Action<TimeSpan, int>? OnWorked { get; init; }
    /// <summary>The workload class of an instance, for the metrics, or null for ordinary work. Unset on a host without classes.</summary>
    internal Func<string, string?>? WorkloadClassOf { get; init; }
    /// <summary>Called at the start of each drain round, outside its retry; for fault witnesses.</summary>
    internal Action? BeforeDrainRound { get; init; }
    /// <summary>Called where a drain round judges the heartbeat answer, inside its retry; for transient-error witnesses.</summary>
    internal Action? BeforeDrainAnswer { get; init; }
    /// <summary>Called once a judgement has taken the recorded answer, before it acts on it; for put-back witnesses.</summary>
    internal Action? AfterAnswerConsumed { get; init; }
}
