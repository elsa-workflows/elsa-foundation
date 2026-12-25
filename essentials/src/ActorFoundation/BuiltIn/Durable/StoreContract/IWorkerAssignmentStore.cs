using Kernel.Durable;

namespace Kernel.Foundation.Hosting;

/// <summary>
/// Background jobs in one engine store. <see cref="WorkerJobs"/> holds the rules; a store supplies a transaction and its rows. An
/// exception rolls the transaction back.
/// </summary>
internal interface IWorkerAssignmentStore
{
    /// <summary>The time on the store's clock, in milliseconds.</summary>
    Task<long> ReadTimeAsync(CancellationToken token);

    /// <summary>Runs <paramref name="work"/> in a transaction that does not write.</summary>
    Task<T> ReadAsync<T>(Func<IWorkerAssignmentTransaction, CancellationToken, Task<T>> work, CancellationToken token);

    /// <summary>Runs <paramref name="work"/> in one transaction and commits what it wrote.</summary>
    Task<T> WriteAsync<T>(Func<IWorkerAssignmentTransaction, CancellationToken, Task<T>> work, CancellationToken token);
}

/// <summary>
/// One open transaction on the background jobs of a store. A <c>Hold</c> method waits for the row and keeps it unchanged until the
/// transaction ends, and what follows it sees what others committed before. Hold the parent before the actor, and the actor before
/// its job, because the actor's owner takes them in that order too.
/// </summary>
internal interface IWorkerAssignmentTransaction
{
    /// <inheritdoc cref="IWorkerAssignmentStore.ReadTimeAsync"/>
    Task<long> ReadTimeAsync(CancellationToken token);

    /// <summary>The parent of the job's actor, when it still runs and lists that actor among its children.</summary>
    Task<WorkerAttachedParent?> ReadParentAsync(WorkerJobIdentity job, string parent, CancellationToken token);

    /// <summary>As <see cref="ReadParentAsync"/>, and keeps the parent unchanged. Others can hold it too.</summary>
    Task<WorkerAttachedParent?> HoldParentAsync(WorkerJobIdentity job, string parent, CancellationToken token);

    /// <summary>The job and its actor, or null when one of them is gone. Holds the actor first.</summary>
    Task<(StoredJobActor Actor, StoredWorkerJob Job)?> HoldJobAsync(WorkerJobIdentity job, CancellationToken token);

    /// <summary>The job, when its result was accepted. Its actor may be gone.</summary>
    Task<StoredWorkerJob?> ReadSettledJobAsync(WorkerJobIdentity job, CancellationToken token);

    /// <summary>The job and its actor, or null when one of them is gone.</summary>
    Task<(StoredJobActor Actor, StoredWorkerJob Job)?> ReadJobAsync(WorkerJobIdentity job, CancellationToken token);

    /// <summary>The job's ticket, or null when the actor no longer waits for the job.</summary>
    Task<Message?> ReadTicketAsync(WorkerJobIdentity job, CancellationToken token);

    /// <summary>
    /// As <see cref="ReadTicketAsync"/>, and keeps the ticket and the message of its <paramref name="deadline"/> unchanged. When the
    /// actor is parked, both must be the ones that its park protects.
    /// </summary>
    Task<Message?> HoldTicketAsync(WorkerJobIdentity job, StoredJobActor actor, long deadline, CancellationToken token);

    /// <summary>The state of the job's actor, or null when it has none.</summary>
    Task<string?> ReadActorStateAsync(WorkerJobIdentity job, CancellationToken token);

    /// <summary>The lowest <paramref name="limit"/> slots in use by the jobs of <paramref name="origin"/>, in order.</summary>
    Task<int[]> ReadTakenSlotsAsync(WorkerJobOrigin origin, int limit, CancellationToken token);

    /// <summary>The result that a worker saved for the held job and its actor has not accepted yet.</summary>
    Task<string?> ReadPendingResultAsync(WorkerJobIdentity job, CancellationToken token);

    /// <summary>
    /// Gives the held job to a worker that has not started it. False, with nothing written, when another job took the slot. The
    /// transaction can't be used after that.
    /// </summary>
    Task<bool> TryAssignAsync(WorkerJobGrant grant, CancellationToken token);

    /// <summary>Records that the held job's worker started it.</summary>
    Task EnterAsync(WorkerJobIdentity job, long at, CancellationToken token);

    Task RenewLeaseAsync(WorkerJobIdentity job, long until, CancellationToken token);

    /// <summary>
    /// Takes the held job from its worker, with the result that the worker may have saved. The job waits again, and no worker may take
    /// it before <paramref name="availableAt"/>.
    /// </summary>
    Task ReleaseAsync(WorkerJobIdentity job, int failedAttempts, long? availableAt, CancellationToken token);

    Task SavePendingResultAsync(WorkerJobIdentity job, string payload, CancellationToken token);

    /// <summary>
    /// Ends the held job: its result replaces the held ticket and deadline in the actor's inbox, and a receipt replaces its slot.
    /// </summary>
    Task AcceptResultAsync(WorkerJobIdentity job, StoredJobActor actor, string payload, WorkerResultReceipt receipt, CancellationToken token);

    /// <summary>Whether a receipt of the tenant ended at <paramref name="now"/> or earlier.</summary>
    Task<bool> HasExpiredReceiptAsync(string tenant, long now, CancellationToken token);

    /// <summary>Deletes at most <paramref name="limit"/> receipts that ended at <paramref name="now"/> or earlier. Skips those that another host deletes.</summary>
    Task<int> DeleteReceiptsAsync(string tenant, long now, int limit, CancellationToken token);

    /// <summary>
    /// The partitions of the tenant's jobs in <paramref name="scan"/>, one entry per job, or null when there are more than
    /// <paramref name="limit"/> jobs. An entry of a job without a saved result is left out of <see cref="WorkerScan.Staged"/>.
    /// </summary>
    Task<int[]?> ReadPartitionsAsync(string tenant, WorkerScan scan, int limit, CancellationToken token);

    /// <summary>Those of <paramref name="partitions"/> that have a job of the tenant in <paramref name="scan"/>.</summary>
    Task<int[]> FindPartitionsAsync(string tenant, int[] partitions, WorkerScan scan, CancellationToken token);

    /// <summary>The waiting jobs of a queue, up to <paramref name="limit"/>.</summary>
    Task<int> CountWaitingAsync(JobQueue queue, int limit, CancellationToken token);

    /// <summary>The jobs of a queue that hold a slot, up to <paramref name="limit"/>.</summary>
    Task<int> CountRunningAsync(JobQueue queue, int limit, CancellationToken token);

    /// <summary>
    /// The workflows with waiting jobs that are due at <paramref name="now"/> and whose actor runs. It looks at <paramref name="limit"/>
    /// due jobs of the queue.
    /// </summary>
    Task<StartableJobs[]> ReadStartableAsync(JobQueue queue, long now, int limit, CancellationToken token);

    /// <summary>A partition's waiting jobs in a queue after <paramref name="after"/>, in the order of actor, creation and generation.</summary>
    Task<WaitingWorkerJob[]> ReadWaitingAsync(JobQueue queue, int partition, WorkerJobIdentity? after, int limit, CancellationToken token);

    /// <summary>A partition's jobs with a saved result after <paramref name="after"/>, in the order of actor, creation and generation.</summary>
    Task<PendingWorkerResult[]> ReadPendingAsync(string tenant, int partition, WorkerJobIdentity? after, int limit, CancellationToken token);

    /// <summary>The assigned jobs whose origin is in the partition, after <paramref name="after"/>, in the order of origin and slot.</summary>
    Task<AssignedWorkerJob[]> ReadAssignedAsync(string tenant, int originPartition, ActiveWorkerCursor? after, int limit, CancellationToken token);
}

/// <summary>The waiting jobs of one workflow in one queue.</summary>
/// <param name="TakenSlots">How many jobs of the workflow run, in all queues.</param>
internal readonly record struct StartableJobs(int Waiting, int TakenSlots);

/// <summary>What decides whether an actor's jobs may run and end.</summary>
/// <param name="Parked">Whether a failure stopped the actor until an operator decides.</param>
/// <param name="KeepsParkedJobs">Whether the parked actor's jobs go on. They stop when an operator ends the park.</param>
internal readonly record struct JobActorState(InstanceStatus Status, bool Retired, bool Suspended, bool Parked, bool KeepsParkedJobs)
{
    internal bool StartsJobs => !Suspended && RunsUnparked;

    /// <summary>A job that has started may go on while its workflow is suspended or parked. Its result waits for the workflow.</summary>
    internal bool KeepsJobs => RunsUnparked || !Retired && Status == InstanceStatus.Faulted && KeepsParkedJobs;

    internal bool AcceptsResults => !Suspended && KeepsJobs;

    private bool RunsUnparked => !Retired && Status == InstanceStatus.Running && !Parked;
}

/// <summary>A job's actor as stored.</summary>
/// <param name="Generated">Whether a workflow created the actor from its own checkpoint.</param>
/// <param name="Jobs">The jobs that the actor waits for.</param>
/// <param name="ParkedJobs">The proof of the jobs that go on while the actor is parked.</param>
/// <param name="ParkedResult">The id of the result that failed when the actor parked.</param>
internal sealed record StoredJobActor(JobActorState State, string Reference, string Fingerprint, bool Generated, string Model, string TypeData,
    KeyValuePair<string, string>[] Labels, string? Parent, string? Fault, string? Jobs, string? ParkedJobs, string? ParkedResult);

/// <summary>A job as stored. Without a slot it waits, unless it has a receipt.</summary>
/// <param name="AttemptNumber">Every attempt that a worker got.</param>
/// <param name="FailedAttempts">The attempts whose code reported a failure. The others were lost with their worker.</param>
/// <param name="AvailableAt">Before this time no worker may take the waiting job.</param>
internal sealed record StoredWorkerJob(WorkerJobOrigin Origin, long Deadline, int AttemptNumber, int FailedAttempts, long? AvailableAt, int? Slot,
    string? Worker, string? Attempt, long? LeaseUntil, long? EnteredAt, bool HasPendingResult, WorkerResultReceipt? Receipt);

/// <summary>What the store remembers of an accepted result, so that a repeated report gets the same answer.</summary>
internal sealed record WorkerResultReceipt(long Until, byte[] Digest);

internal sealed record WaitingWorkerJob(WorkerJobIdentity Job, int AttemptNumber, long Deadline, long? AvailableAt, int TakenSlots);

/// <param name="Actor">Null when the job's actor is gone.</param>
internal sealed record PendingWorkerResult(WorkerJobGrant Grant, JobActorState? Actor);

internal sealed record AssignedWorkerJob(WorkerJobGrant Grant, bool HasPendingResult);
