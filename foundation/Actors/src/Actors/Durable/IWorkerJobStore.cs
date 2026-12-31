using System.Text.Json;
using Elsa.Actors.Jobs;

namespace Elsa.Actors.Durable;

// An optional store capability for durable jobs. Workflow state still changes on the owner loop.
internal interface IWorkerJobStore
{
    Task<int> SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token);
    // Null means unknown or over budget. A complete answer is useful only for the current sweep.
    ValueTask<int[]?> ReadSparseWorkerScopesAsync(string tenant, WorkerScan scan, CancellationToken token) => new((int[]?)null);
    Task<int[]> ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token);
    /// <summary>Counts the jobs of all hosts, each kind up to <paramref name="limit"/>.</summary>
    /// <param name="jobsPerWorkflow">When set, only the waiting jobs count that a free worker could start under this limit.</param>
    Task<WorkerJobCount> CountWorkerJobsAsync(JobQueue queue, int limit, int? jobsPerWorkflow, CancellationToken token);
    Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(JobQueue queue, int partition, WorkerJobIdentity? after, int limit, CancellationToken token);
    /// <summary>Reads what a host needs to choose the code of a waiting job. Only an actor of <paramref name="stateForActorType"/> also brings its state.</summary>
    Task<QueuedWorkerDispatch?> ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, string? stateForActorType, CancellationToken token);
    /// <summary>As <see cref="ReadQueuedWorkerDispatchAsync"/>, for a job that was offered to another scheduler and not taken since.</summary>
    Task<QueuedWorkerDispatch?> ReadOfferedWorkerDispatchAsync(OfferedWorkerJob offer, string? stateForActorType, CancellationToken token);
    /// <summary>Exchanges an offer for an attempt of <paramref name="worker"/>. The offer cannot be used again.</summary>
    Task<WorkerJobGrant?> TryTakeOfferedWorkerJobAsync(OfferedWorkerJob offer, string worker, TimeSpan lease, CancellationToken token);
    /// <summary>Ends an offer that nobody took, so that the job waits for a worker again.</summary>
    Task<bool> TryReturnOfferedWorkerJobAsync(OfferedWorkerJob offer, CancellationToken token);
    Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker, int limit, TimeSpan lease, CancellationToken token);
    /// <summary>
    /// Reads a job after the commit that should have given it to this host. Null when the host did not get it. The job counts as entered,
    /// so the host may run its code without another write.
    /// </summary>
    Task<StartedJob?> ReadStartedWorkerJobAsync(JobStart start, string? stateForActorType, CancellationToken token);
    /// <summary>Gives back a job that a commit gave to this host, and whose code the host has not run. The attempt does not count.</summary>
    Task<bool> TryReturnStartedWorkerJobAsync(JobStart start, CancellationToken token);
    ValueTask<long> ReadWorkerTimeAsync(CancellationToken token);
    FoundationSelfIssuer? WorkerIssuer { get; }
    Task<WorkerCallbackBinding?> ReadWorkerBindingAsync(WorkerJobGrant grant, CancellationToken token,
        WorkerCallbackBinding? deniedBinding = null, string? expectedPayload = null);
    Task<WorkerEntryResult> TryEnterAsync(WorkerJobGrant grant, WorkerCallbackBinding expected, string? expectedPayload, CancellationToken token);
    Task<WorkerJobGrant?> TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token);
    Task<StageWorkerCompletion> StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token);
    Task<StagedWorkerCompletionPage> ReadStagedWorkerCompletionsAsync(string tenant, int partition, WorkerJobIdentity? after, int limit, CancellationToken token);
    Task<ExpiredWorkerGrantPage> ReadExpiredWorkerGrantsAsync(string tenant, int originPartition, ActiveWorkerCursor? after, int limit, CancellationToken token);
    /// <summary>Makes the job of an expired attempt available again.</summary>
    Task<bool> TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token);
    /// <summary>Gives a job back before its lease ends. Only its worker may call this, after the job's code has returned without a result.</summary>
    Task<bool> TryReleaseWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token);
    /// <summary>Gives a failed job back, and keeps every worker from it for <paramref name="delay"/>.</summary>
    Task<RetryWorkerJob> TryRetryWorkerJobAsync(WorkerJobGrant grant, TimeSpan delay, CancellationToken token);
}

/// <summary>Whether a failed job runs again. <c>TooLate</c> means that its deadline comes before the next attempt.</summary>
internal enum RetryWorkerJob { Refused, Retried, TooLate }

/// <summary>The jobs of one tenant that one worker pool runs.</summary>
internal readonly record struct JobQueue(string Tenant, string Pool);

/// <summary>The jobs that a sweep looks for: the waiting ones of a pool, those with a saved result, or those that a worker has.</summary>
internal readonly record struct WorkerScan
{
    internal enum Jobs { Queued, Staged, Assigned }

    internal static WorkerScan Queued(string pool) => new() { Kind = Jobs.Queued, Pool = pool };
    internal static WorkerScan Staged => new() { Kind = Jobs.Staged };
    internal static WorkerScan Assigned => new() { Kind = Jobs.Assigned };

    internal Jobs Kind { get; private init; }
    /// <summary>The pool of the waiting jobs. The other scans look at every pool.</summary>
    internal string? Pool { get; private init; }
}

internal delegate Task<WorkerResultDisposition> AcceptStagedResult(WorkerJobGrant grant, TimeSpan receiptRetention, CancellationToken token);

/// <summary>Offers a result that is stored nowhere to the owner of the workflow. False when the worker still has to store it.</summary>
internal delegate Task<bool> HandInResult(WorkerJobGrant grant, JobFinished outcome, TimeSpan receiptRetention);

internal sealed record WorkerCallbackBinding(string Reference, string Model, string TypeData,
    KeyValuePair<string, string>[] Labels, string? Parent, string? Fault, WorkerGeneratedChild? Generated = null)
{
    internal bool MatchesRoute(WorkerCallbackBinding other) =>
        Reference == other.Reference && Model == other.Model && Parent == other.Parent && Generated == other.Generated;

    internal bool Matches(WorkerCallbackBinding other) =>
        MatchesRoute(other) && TypeData == other.TypeData && Fault == other.Fault && Labels.AsSpan().SequenceEqual(other.Labels);
}

internal sealed record WorkerAttachedParent(string Actor, string Reference, string Fingerprint);
internal sealed record WorkerGeneratedChild(string BirthFingerprint, WorkerAttachedParent? Parent);

// Only a change to the same live job's header permits another eligibility check.
internal readonly record struct WorkerEntryResult(WorkerEntry? Entered = null, WorkerCallbackBinding? Changed = null);

internal sealed record WorkerEntry(WorkerCallbackBinding Binding, Elsa.Actors.Addressing.InstanceRef Target, JobTicket Ticket, int FailedAttempts);

internal sealed record WorkerJobIdentity(string Tenant, int Partition, string Actor, long Creation, string Key, long Generation);

/// <summary>The grant that a host made for another scheduler, as the scheduler carries it.</summary>
internal sealed record OfferedWorkerJob(WorkerJobIdentity Job, string Attempt)
{
    internal string ToReference() => JsonSerializer.Serialize(this);

    internal static OfferedWorkerJob Read(string reference)
    {
        try
        {
            if (JsonSerializer.Deserialize<OfferedWorkerJob>(reference) is { Job: { Tenant: not null, Actor: not null, Key: not null }, Attempt: not null } offer) return offer;
        }
        catch (JsonException) { }
        throw new ArgumentException("This is not the reference of a background job.", nameof(reference));
    }
}

internal sealed record WorkerJobOrigin(string Tenant, int Partition, string Actor, long Creation);
internal sealed record WorkerJobGrant(WorkerJobIdentity Job, WorkerJobOrigin Origin, string Worker, string Attempt,
    int Slot, int AttemptNumber, long LeaseUntil, long Deadline)
{
    // A worker can report only while its lease is valid. The owner can recover a body already staged
    // under that lease until the original deadline. This never renews the worker.
    internal static bool MaySettle(long now, long deadline, long? leaseUntil, bool fromStoredResult) =>
        now < deadline && (fromStoredResult || now < leaseUntil);

    // Once the original deadline passes only the owner can issue timeout. A held workflow
    // must not continue charging that worker slot while waiting for Resume or Recover.
    internal static bool MayRelease(long now, long deadline, long? leaseUntil, bool hasStoredResult) =>
        now >= leaseUntil && (!hasStoredResult || now >= deadline);
}
internal sealed record WorkerJobCount(int Waiting, int Running);
internal sealed record QueuedWorkerJob(WorkerJobIdentity Job, int PriorAttempt, long OccupiedSlots = 0);
internal sealed record QueuedWorkerJobPage(QueuedWorkerJob[] Jobs, WorkerJobIdentity? Next);
internal sealed record QueuedWorkerDispatch(QueuedWorkerJob Queued, string Model, string? Arguments, string TicketPayload,
    WorkerCallbackBinding Binding, long Deadline, string? ActorState, WorkerJobOrigin? DetachedOrigin = null, string Pool = JobPool.Default);
internal sealed record ActiveWorkerCursor(string Origin, long Creation, int Slot);
internal sealed record ExpiredWorkerGrantPage(WorkerJobGrant[] Grants, ActiveWorkerCursor? Next);
internal enum StageWorkerCompletion { Refused, Staged, AlreadyStaged, AlreadyAccepted }
internal sealed record StagedWorkerCompletionPage(WorkerJobGrant[] Grants, WorkerJobIdentity? Next);
