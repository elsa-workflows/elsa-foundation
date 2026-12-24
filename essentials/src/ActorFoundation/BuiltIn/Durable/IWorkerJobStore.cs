namespace Kernel.Durable;

// An optional store capability for durable jobs. Workflow state still changes on the owner loop.
internal interface IWorkerJobStore
{
    Task<int> SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token);
    bool SupportsWorkerScopeHints { get; }
    // Null means unknown or over budget. A complete answer is useful only for the current sweep.
    ValueTask<int[]?> ReadSparseWorkerScopesAsync(string tenant, WorkerScan scan, CancellationToken token) => new((int[]?)null);
    Task<int[]> ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token);
    Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(string tenant, int partition, WorkerJobIdentity? after, int limit, CancellationToken token);
    Task<QueuedWorkerDispatch?> ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, CancellationToken token, WorkerDispatchRead read = default);
    Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker, int limit, TimeSpan lease, CancellationToken token);
    ValueTask<long> ReadWorkerTimeAsync(CancellationToken token);
    FoundationSelfIssuer? WorkerIssuer { get; }
    Task<WorkerCallbackBinding?> ReadWorkerBindingAsync(WorkerJobGrant grant, CancellationToken token,
        WorkerCallbackBinding? deniedBinding = null, string? expectedPayload = null);
    Task<WorkerEntryResult> TryEnterAsync(WorkerJobGrant grant, WorkerCallbackBinding expected, string? expectedPayload, CancellationToken token);
    Task<WorkerJobGrant?> TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token);
    Task<StageWorkerCompletion> StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token);
    Task<StagedWorkerCompletionPage> ReadStagedWorkerCompletionsAsync(string tenant, int partition, WorkerJobIdentity? after, int limit, CancellationToken token);
    Task<ExpiredWorkerGrantPage> ReadExpiredWorkerGrantsAsync(string tenant, int originPartition, ActiveWorkerCursor? after, int limit, CancellationToken token);
    Task<bool> TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token);
}

// Only request the additional stored facts needed for this address. An ordinary
// published ticket needs neither the root state nor the parent membership proof.
internal enum WorkerDispatchContent { PublishedOnly, IncludeState, IncludeChildBirth }

internal readonly record struct WorkerDispatchRead(WorkerDispatchContent Content, string? Model, string? HostModel = null)
{
    // Reject a different unpinned model before a store fetches its parent or job payload.
    internal bool Matches(string? executable, string model) =>
        executable is not null || Model is not null && Model == model || HostModel is not null && HostModel == model;
}

internal enum WorkerScan { Queued, Staged, Assigned }

internal delegate Task<WorkerResultDisposition> AcceptStagedResult(WorkerJobGrant grant, TimeSpan receiptRetention, CancellationToken token);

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

internal sealed record WorkerEntry(WorkerCallbackBinding Binding, Kernel.Runtime.InstanceRef Target, JobTicket Ticket);

internal sealed record WorkerJobIdentity(string Tenant, int Partition, string Actor, long Creation, string Key, long Generation);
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
internal sealed record QueuedWorkerJob(WorkerJobIdentity Job, int PriorAttempt, long OccupiedSlots = 0);
internal sealed record QueuedWorkerJobPage(QueuedWorkerJob[] Jobs, WorkerJobIdentity? Next);
internal sealed record QueuedWorkerDispatch(QueuedWorkerJob Queued, string Model, string? Executable,
    string? Arguments, string TicketPayload, WorkerCallbackBinding Binding, long Deadline, string? CommittedState, WorkerJobOrigin? DetachedOrigin = null);
internal sealed record ActiveWorkerCursor(string Origin, long Creation, int Slot);
internal sealed record ExpiredWorkerGrantPage(WorkerJobGrant[] Grants, ActiveWorkerCursor? Next);
internal enum StageWorkerCompletion { Refused, Staged, AlreadyStaged, AlreadyAccepted }
internal sealed record StagedWorkerCompletionPage(WorkerJobGrant[] Grants, WorkerJobIdentity? Next);
