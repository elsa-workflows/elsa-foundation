using System.Security.Cryptography;
using System.Text;
using Elsa.Actors.Addressing;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Jobs;

/// <summary>
/// The rules of background jobs: who may run a waiting job, for how long, and which result counts. They are the same for every
/// <see cref="IWorkerAssignmentStore"/>.
/// </summary>
/// <remarks>
/// A grant gives one worker one attempt at a job. It holds a slot of the workflow that asked for the work, and its lease ends unless
/// the worker renews it. The job's own deadline never moves. A worker needs no ownership of the partition: it saves the result, and
/// the owner of the partition accepts it. An owner in the worker's own host takes the result from memory instead, and ends the job in the turn that
/// uses it.
/// </remarks>
internal sealed class WorkerJobs(IWorkerAssignmentStore store, FoundationSelfIssuer? issuer) : IWorkerJobStore
{
    private const int MostPerPage = 500;

    public FoundationSelfIssuer? WorkerIssuer => issuer;

    public ValueTask<long> ReadWorkerTimeAsync(CancellationToken token) => new(store.ReadTimeAsync(token));

    public ValueTask<int[]?> ReadSparseWorkerScopesAsync(string tenant, WorkerScan scan, CancellationToken token) =>
        new(store.ReadAsync((jobs, ct) => jobs.ReadPartitionsAsync(tenant, scan, JobWorkers.ScopeBatchSize, ct), token));

    public Task<int[]> ReadWorkerScopesAsync(string tenant, int[] scopes, WorkerScan scan, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(scopes.Length, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scopes.Length, JobWorkers.ScopeBatchSize);
        return store.ReadAsync((jobs, ct) => jobs.FindPartitionsAsync(tenant, scopes, scan, ct), token);
    }

    public Task<WorkerJobCount> CountWorkerJobsAsync(JobQueue queue, int limit, int? jobsPerWorkflow, CancellationToken token) =>
        store.ReadAsync(async (jobs, ct) => new WorkerJobCount(
            jobsPerWorkflow is { } most ? await CountStartableAsync(jobs, queue, limit, most, ct) : await jobs.CountWaitingAsync(queue, limit, ct),
            await jobs.CountRunningAsync(queue, limit, ct)), token);

    private static async Task<int> CountStartableAsync(IWorkerAssignmentTransaction jobs, JobQueue queue, int limit, int jobsPerWorkflow, CancellationToken token)
    {
        var workflows = await jobs.ReadStartableAsync(queue, await jobs.ReadTimeAsync(token), limit, token);
        return workflows.Sum(workflow => Math.Clamp(jobsPerWorkflow - workflow.TakenSlots, 0, workflow.Waiting));
    }

    // This only finds candidates. The grant checks the job again.
    public Task<QueuedWorkerJobPage> ReadQueuedWorkerJobsAsync(JobQueue queue, int partition, WorkerJobIdentity? after, int limit,
        CancellationToken token)
    {
        RequirePage(queue.Tenant, partition, after, limit);
        return store.ReadAsync(async (jobs, ct) =>
        {
            var now = await jobs.ReadTimeAsync(ct);
            var page = await jobs.ReadWaitingAsync(queue, partition, after, limit, ct);
            return new QueuedWorkerJobPage(page.Where(row => row.Deadline > now && !(row.AvailableAt > now) && row.AttemptNumber < int.MaxValue)
                .Select(row => new QueuedWorkerJob(row.Job, row.AttemptNumber, row.TakenSlots)).ToArray(),
                page.Length == limit ? page[^1].Job : null);
        }, token);
    }

    public Task<QueuedWorkerDispatch?> ReadQueuedWorkerDispatchAsync(QueuedWorkerJob candidate, string? stateForActorType, CancellationToken token) =>
        ReadDispatchAsync(candidate.Job, (stored, now) => Waits(stored, candidate.PriorAttempt) && IsDue(stored, now), stateForActorType, token);

    public Task<QueuedWorkerDispatch?> ReadOfferedWorkerDispatchAsync(OfferedWorkerJob offer, string? stateForActorType, CancellationToken token) =>
        ReadDispatchAsync(offer.Job, (stored, now) => IsOffered(stored, offer, now), stateForActorType, token);

    private Task<QueuedWorkerDispatch?> ReadDispatchAsync(WorkerJobIdentity job, Func<StoredWorkerJob, long, bool> isAvailable, string? stateForActorType,
        CancellationToken token) =>
        store.ReadAsync(async (jobs, ct) =>
            job.Creation == 1 && await jobs.ReadJobAsync(job, ct) is var (actor, stored) && isAvailable(stored, await jobs.ReadTimeAsync(ct))
                ? (await ReadWorkAsync(jobs, job, actor, stored, stateForActorType, ct))?.Dispatch : null, token);

    public Task<StartedJob?> ReadStartedWorkerJobAsync(JobStart start, string? stateForActorType, CancellationToken token) =>
        store.ReadAsync(async (jobs, ct) =>
        {
            var job = start.Job;
            if (await jobs.ReadJobAsync(job, ct) is not var (actor, stored) || stored.Slot is not { } slot || stored.Attempt != start.Attempt) return null;
            var now = await jobs.ReadTimeAsync(ct);
            return new StartedJob(
                new(job, stored.Origin, start.Worker, start.Attempt, slot, stored.AttemptNumber, stored.LeaseUntil!.Value, stored.Deadline),
                now < stored.LeaseUntil ? await ReadWorkAsync(jobs, job, actor, stored, stateForActorType, ct) : null, now);
        }, token);

    /// <summary>The job that a commit gives to the host that asked for it, from what that commit writes. The actor has no parent.</summary>
    internal static StartedJob Give(WorkerJobGrant grant, WorkerCallbackBinding binding, Message message, JobTicket ticket, long now) =>
        new(grant, Work(new(grant.Job, grant.AttemptNumber), binding, message, ticket, grant.Deadline, state: null, detachedFrom: null, failedAttempts: 0), now);

    private static (QueuedWorkerDispatch Dispatch, WorkerEntry Entry) Work(QueuedWorkerJob queued, WorkerCallbackBinding binding, Message message,
        JobTicket ticket, long deadline, string? state, WorkerJobOrigin? detachedFrom, int failedAttempts) =>
        (new(queued, binding.Model, ticket.Arguments, message.Payload!, binding, deadline, state, detachedFrom, ticket.Pool ?? JobPool.Default),
            new(binding, message.Target, ticket, failedAttempts));

    /// <summary>What a worker needs to run the job, or null when its actor starts no jobs now.</summary>
    private static async Task<(QueuedWorkerDispatch Dispatch, WorkerEntry Entry)?> ReadWorkAsync(IWorkerAssignmentTransaction jobs, WorkerJobIdentity job,
        StoredJobActor actor, StoredWorkerJob stored, string? stateForActorType, CancellationToken token)
    {
        if (!actor.State.StartsJobs) return null;

        // A workflow created this actor from its own checkpoint. Its birth, and its parent while attached, must still be the same at entry.
        var generatedBirth = actor.Generated && new InstanceRef(job.Actor).ChildAddress && CreationProtocol.IsPhysicalAddress(job.Actor);
        WorkerGeneratedChild? generated = null;
        WorkerJobOrigin? detachedFrom = null;
        if (stored.Origin != OwnOrigin(job))
        {
            if (!generatedBirth || actor.Parent is not null || stored.Origin.Actor == job.Actor ||
                stored.Origin.Partition != new InstanceRef(stored.Origin.Actor).Partition) return null;
            detachedFrom = stored.Origin;
        }
        else if (actor.Parent is { } parent)
        {
            if (!generatedBirth || !IsChildOf(job, parent) || await jobs.ReadParentAsync(job, parent, token) is not { } attached) return null;
            generated = new(actor.Fingerprint, attached);
        }
        else if (generatedBirth) generated = new(actor.Fingerprint, null);

        if (await ReadTicketAsync(jobs, job, stored, token) is not { } message ||
            RootJobTicket.Read(message, job.Actor, actor.Model) is not { } ticket) return null;
        var state = actor.Model == stateForActorType ? await jobs.ReadActorStateAsync(job, token) : null;
        return Work(new(job, stored.AttemptNumber), Binding(actor, generated), message, ticket, stored.Deadline, state, detachedFrom, stored.FailedAttempts);
    }

    public Task<WorkerJobGrant?> TryGrantDispatchedWorkerJobAsync(QueuedWorkerDispatch dispatch, string worker, int limit, TimeSpan lease,
        CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(worker);
        if (!FoundationMetadataLimits.FitsLiveWaitName(worker)) throw new ArgumentException("Invalid worker identity.", nameof(worker));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var leaseMs = Milliseconds(lease, nameof(lease));
        var job = dispatch.Queued.Job;
        return store.WriteAsync<WorkerJobGrant?>(async (jobs, ct) =>
        {
            if (!await HoldsParentAsync(jobs, job, dispatch.Binding.Generated, ct)) return null;
            if (await HoldAsync(jobs, job, ct) is not var (actor, stored) || !actor.State.StartsJobs ||
                !Waits(stored, dispatch.Queued.PriorAttempt) || stored.AttemptNumber == int.MaxValue ||
                stored.Origin != (dispatch.DetachedOrigin ?? OwnOrigin(job))) return null;
            if (await ReadTicketAsync(jobs, job, stored, ct) is not { } ticket || ticket.Payload != dispatch.TicketPayload) return null;
            if (dispatch.Binding.Generated is { } generated &&
                !(MatchesBirth(actor, generated) && Binding(actor, generated).Matches(dispatch.Binding))) return null;

            var taken = await jobs.ReadTakenSlotsAsync(stored.Origin, limit, ct);
            if (taken.Length == limit) return null;
            var now = await jobs.ReadTimeAsync(ct);
            if (!IsDue(stored, now)) return null;
            var grant = new WorkerJobGrant(job, stored.Origin, worker, Guid.NewGuid().ToString("N"), FirstFreeSlot(taken),
                stored.AttemptNumber + 1, Math.Min(checked(now + leaseMs), stored.Deadline), stored.Deadline);
            return await jobs.TryAssignAsync(grant, ct) ? grant : null;
        }, token);
    }

    // The attempt gets a new identity, so a scheduler that repeats the offer finds nothing to run. It keeps its slot and its number.
    public Task<WorkerJobGrant?> TryTakeOfferedWorkerJobAsync(OfferedWorkerJob offer, string worker, TimeSpan lease, CancellationToken token)
    {
        var leaseMs = Milliseconds(lease, nameof(lease));
        return store.WriteAsync<WorkerJobGrant?>(async (jobs, ct) =>
        {
            var job = offer.Job;
            if (await HoldAsync(jobs, job, ct) is not var (actor, stored) || !actor.State.StartsJobs ||
                await ReadTicketAsync(jobs, job, stored, ct) is null) return null;
            var now = await jobs.ReadTimeAsync(ct);
            if (!IsOffered(stored, offer, now)) return null;
            var grant = new WorkerJobGrant(job, stored.Origin, worker, Guid.NewGuid().ToString("N"), stored.Slot!.Value,
                stored.AttemptNumber, Math.Min(checked(now + leaseMs), stored.Deadline), stored.Deadline);
            return await jobs.TryAssignAsync(grant, ct) ? grant : null;
        }, token);
    }

    public Task<WorkerCallbackBinding?> ReadWorkerBindingAsync(WorkerJobGrant grant, CancellationToken token,
        WorkerCallbackBinding? deniedBinding = null, string? expectedPayload = null) =>
        store.WriteAsync(async (jobs, ct) =>
        {
            if (await ReadEntryAsync(jobs, grant, expectedPayload, deniedBinding?.Generated, ct) is not { Entry.Binding: var binding }) return null;
            if (deniedBinding is null) return binding;
            // A denied predicate cannot spend the grant. Return fresh facts only for the same live route.
            return binding.Generated is null && binding.MatchesRoute(deniedBinding) && !binding.Matches(deniedBinding) ? binding : null;
        }, token);

    // An attempt enters once, before its worker runs the job's code.
    public Task<WorkerEntryResult> TryEnterAsync(WorkerJobGrant grant, WorkerCallbackBinding expected, string? expectedPayload,
        CancellationToken token) =>
        store.WriteAsync(async (jobs, ct) =>
        {
            if (await ReadEntryAsync(jobs, grant, expectedPayload, expected.Generated, ct) is not var (entry, now)) return default;
            var binding = entry.Binding;
            if (!binding.Matches(expected))
                return binding.Generated is null && binding.MatchesRoute(expected) ? new(Changed: binding) : default;
            await jobs.EnterAsync(grant.Job, now, ct);
            return new WorkerEntryResult(Entered: entry);
        }, token);

    // The returned horizon is the worker's next expected value. A replay of an older acknowledgement
    // can observe the current horizon while the exact attempt is still live.
    public Task<WorkerJobGrant?> TryRenewWorkerGrantAsync(WorkerJobGrant grant, TimeSpan lease, CancellationToken token)
    {
        var leaseMs = Milliseconds(lease, nameof(lease));
        return store.WriteAsync(async (jobs, ct) =>
        {
            var job = grant.Job;
            if (await HoldAsync(jobs, job, ct) is not var (actor, stored) || !actor.State.KeepsJobs || !Matches(stored, grant) ||
                stored.HasPendingResult || stored.LeaseUntil is not { } current || grant.LeaseUntil > current ||
                await ReadTicketAsync(jobs, job, stored, ct) is null) return null;

            var now = await jobs.ReadTimeAsync(ct);
            if (now >= current || now >= stored.Deadline) return null;
            if (grant.LeaseUntil < current) return grant with { LeaseUntil = current };
            var until = now + Math.Min(leaseMs, stored.Deadline - now);
            if (until <= current) return grant;
            await jobs.RenewLeaseAsync(job, until, ct);
            return grant with { LeaseUntil = until };
        }, token);
    }

    public Task<bool> TryExpireWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) =>
        ReleaseAsync(grant.Job, (now, stored) => Matches(stored, grant) &&
            WorkerJobGrant.MayRelease(now, stored.Deadline, stored.LeaseUntil, stored.HasPendingResult), token);

    public Task<bool> TryReleaseWorkerGrantAsync(WorkerJobGrant grant, CancellationToken token) =>
        ReleaseAsync(grant.Job, (now, stored) => Matches(stored, grant) && now < stored.LeaseUntil && !stored.HasPendingResult, token);

    public Task<bool> TryReturnStartedWorkerJobAsync(JobStart start, CancellationToken token) =>
        ReleaseAsync(start.Job, (now, stored) => stored.Slot is not null && stored.Attempt == start.Attempt && now < stored.LeaseUntil && !stored.HasPendingResult, token, unused: true);

    public Task<bool> TryReturnOfferedWorkerJobAsync(OfferedWorkerJob offer, CancellationToken token) =>
        ReleaseAsync(offer.Job, (now, stored) => IsOffered(stored, offer, now), token);

    // The job keeps its deadline, and the next attempt competes for a slot again. The old attempt can't be used any more. One that never
    // ran the job's code leaves no trace in the count, because the next one would be told that it may have had an effect.
    private Task<bool> ReleaseAsync(WorkerJobIdentity job, Func<long, StoredWorkerJob, bool> mayRelease, CancellationToken token,
        bool unused = false) =>
        store.WriteAsync(async (jobs, ct) =>
        {
            if (await HoldAsync(jobs, job, ct) is not var (actor, stored) || !actor.State.KeepsJobs ||
                !mayRelease(await jobs.ReadTimeAsync(ct), stored) ||
                actor.State.Parked && await ReadTicketAsync(jobs, job, stored, ct) is null) return false;
            var attempts = unused || stored.EnteredAt is null ? stored.AttemptNumber - 1 : stored.AttemptNumber;
            await jobs.ReleaseAsync(job, attempts, stored.FailedAttempts, availableAt: null, ct);
            return true;
        }, token);

    // The next attempt has a number of its own, so a repeated or late report of this failure changes nothing.
    public Task<RetryWorkerJob> TryRetryWorkerJobAsync(WorkerJobGrant grant, TimeSpan delay, CancellationToken token)
    {
        var delayMs = (long)Math.Ceiling(delay.TotalMilliseconds);
        return store.WriteAsync(async (jobs, ct) =>
        {
            if (await HoldAsync(jobs, grant.Job, ct) is not var (actor, stored) || !actor.State.KeepsJobs || !Matches(stored, grant) ||
                stored.EnteredAt is null || stored.HasPendingResult ||
                await ReadTicketAsync(jobs, grant.Job, stored, ct) is null) return RetryWorkerJob.Refused;
            var now = await jobs.ReadTimeAsync(ct);
            if (now >= stored.LeaseUntil || now >= stored.Deadline) return RetryWorkerJob.Refused;
            if (delayMs >= stored.Deadline - now) return RetryWorkerJob.TooLate;
            await jobs.ReleaseAsync(grant.Job, stored.AttemptNumber, stored.FailedAttempts + 1, now + delayMs, ct);
            return RetryWorkerJob.Retried;
        }, token);
    }

    // The grant authorizes a worker to save its result. Only the owner of the partition can accept it.
    public Task<StageWorkerCompletion> StageWorkerCompletionAsync(WorkerJobGrant grant, JobFinished outcome, CancellationToken token)
    {
        if (!IsOutcomeOf(grant, outcome)) return Task.FromResult(StageWorkerCompletion.Refused);
        var payload = JobResultEncoding.Payload(outcome);
        return store.WriteAsync(async (jobs, ct) =>
        {
            var job = grant.Job;
            var held = await jobs.HoldJobAsync(job, ct);
            if ((held?.Job ?? await jobs.ReadSettledJobAsync(job, ct)) is not { } stored) return StageWorkerCompletion.Refused;
            if (stored.Receipt is { } receipt)
                return MatchesReceipt(stored, receipt, grant, await jobs.ReadTimeAsync(ct), Digest(payload))
                    ? StageWorkerCompletion.AlreadyAccepted : StageWorkerCompletion.Refused;

            if (held?.Actor is not { State.KeepsJobs: true } actor || !Registers(actor, job) || !Matches(stored, grant) || stored.EnteredAt is null ||
                await ReadTicketAsync(jobs, job, stored, ct) is null) return StageWorkerCompletion.Refused;
            var now = await jobs.ReadTimeAsync(ct);
            if (now >= stored.LeaseUntil || now >= stored.Deadline) return StageWorkerCompletion.Refused;
            if (stored.HasPendingResult)
                return await jobs.ReadPendingResultAsync(job, ct) == payload ? StageWorkerCompletion.AlreadyStaged : StageWorkerCompletion.Refused;
            if (outcome.Error == JobResultEncoding.DeadlineError) return StageWorkerCompletion.Refused;
            await jobs.SavePendingResultAsync(job, payload, ct);
            return StageWorkerCompletion.Staged;
        }, token);
    }

    // The cursor comes from the whole page, so that a page of suspended workflows doesn't stop the sweep.
    public Task<StagedWorkerCompletionPage> ReadStagedWorkerCompletionsAsync(string tenant, int partition, WorkerJobIdentity? after, int limit,
        CancellationToken token)
    {
        RequirePage(tenant, partition, after, limit);
        return store.ReadAsync(async (jobs, ct) =>
        {
            var now = await jobs.ReadTimeAsync(ct);
            var page = await jobs.ReadPendingAsync(tenant, partition, after, limit, ct);
            return new StagedWorkerCompletionPage(
                page.Where(row => row is { Actor.AcceptsResults: true } && row.Grant.Deadline > now).Select(row => row.Grant).ToArray(),
                page.Length == limit ? page[^1].Grant.Job : null);
        }, token);
    }

    public Task<ExpiredWorkerGrantPage> ReadExpiredWorkerGrantsAsync(string tenant, int originPartition, ActiveWorkerCursor? after, int limit,
        CancellationToken token)
    {
        RequireLimit(limit);
        return store.ReadAsync(async (jobs, ct) =>
        {
            var now = await jobs.ReadTimeAsync(ct);
            var page = await jobs.ReadAssignedAsync(tenant, originPartition, after, limit, ct);
            return new ExpiredWorkerGrantPage(
                page.Where(row => WorkerJobGrant.MayRelease(now, row.Grant.Deadline, row.Grant.LeaseUntil, row.HasPendingResult))
                    .Select(row => row.Grant).ToArray(),
                page.Length == limit ? new(page[^1].Grant.Origin.Actor, page[^1].Grant.Origin.Creation, page[^1].Grant.Slot) : null);
        }, token);
    }

    public async Task<int> SweepWorkerReceiptsAsync(string tenant, int limit, CancellationToken token)
    {
        if (limit is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(limit));
        // An idle host sweeps every second. On SQLite a write transaction would keep every other writer out.
        if (!await store.ReadAsync(async (jobs, ct) => await jobs.HasExpiredReceiptAsync(tenant, await jobs.ReadTimeAsync(ct), ct), token)) return 0;
        return await store.WriteAsync((jobs, ct) => jobs.DeleteReceiptsAsync(tenant, limit, ct), token);
    }

    /// <summary>
    /// Accepts a worker's result inside the commit of the partition's owner. The payload is the accepted one, or null when it is not known here.
    /// </summary>
    /// <param name="submitted">The result that the worker reports, or null to take the one that it saved.</param>
    /// <param name="taken">Whether a turn took the result in time. From then on it counts until another attempt has the job, whatever the time is.</param>
    internal static async Task<(WorkerResultDisposition Disposition, string? Payload)> SettleAsync(IWorkerAssignmentTransaction jobs,
        WorkerJobGrant grant, JobFinished? submitted, bool taken, TimeSpan receiptRetention, CancellationToken token)
    {
        var job = grant.Job;
        var receiptMs = Milliseconds(receiptRetention, nameof(receiptRetention));
        var payload = submitted is null ? null : JobResultEncoding.Payload(submitted);
        var held = await jobs.HoldJobAsync(job, token);
        if ((held?.Job ?? await jobs.ReadSettledJobAsync(job, token)) is not { } stored) return default;
        if (stored.Receipt is { } receipt)
            return MatchesReceipt(stored, receipt, grant, await jobs.ReadTimeAsync(token), payload is null ? null : Digest(payload))
                ? (WorkerResultDisposition.AlreadyAccepted, payload) : default;

        // Only the deadline's own message records a timeout, so that a report can't use its reserved error.
        if (submitted?.Error == JobResultEncoding.DeadlineError || held?.Actor is not { State.AcceptsResults: true } actor || !Registers(actor, job) ||
            !(taken ? IsLast(stored, grant) : Matches(stored, grant) && stored.EnteredAt is not null) || payload is null && !stored.HasPendingResult ||
            await ReadTicketAsync(jobs, job, stored, token) is null) return default;
        var now = await jobs.ReadTimeAsync(token);
        if (!taken && !WorkerJobGrant.MaySettle(now, stored.Deadline, stored.LeaseUntil, fromStoredResult: payload is null)) return default;

        var pending = stored.HasPendingResult ? await jobs.ReadPendingResultAsync(job, token) : null;
        if (pending is not null && payload is not null && pending != payload) return default;
        payload ??= pending!;
        if (payload == JobResultEncoding.Payload(new(job.Key, null, JobResultEncoding.DeadlineError)) ||
            actor.State.Parked && !FoundationMetadataLimits.FitsContent(payload)) return default;
        await jobs.AcceptResultAsync(grant, payload, now, new(checked(now + receiptMs), Digest(payload)), token);
        return (WorkerResultDisposition.Accepted, payload);
    }

    internal static bool IsOutcomeOf(WorkerJobGrant grant, JobFinished outcome) =>
        outcome.Key == grant.Job.Key && (outcome.Result is null) != (outcome.Error is null);

    private static async Task<(WorkerEntry Entry, long Now)?> ReadEntryAsync(
        IWorkerAssignmentTransaction jobs, WorkerJobGrant grant, string? expectedPayload, WorkerGeneratedChild? generated, CancellationToken token)
    {
        var job = grant.Job;
        if (!await HoldsParentAsync(jobs, job, generated, token) ||
            await HoldAsync(jobs, job, token) is not var (actor, stored) || !actor.State.StartsJobs ||
            !Matches(stored, grant) || stored.EnteredAt is not null || !MatchesBirth(actor, generated) ||
            await ReadTicketAsync(jobs, job, stored, token) is not { } message ||
            expectedPayload is not null && message.Payload != expectedPayload ||
            RootJobTicket.Read(message, job.Actor, actor.Model) is not { } ticket) return null;
        var now = await jobs.ReadTimeAsync(token);
        return now < stored.LeaseUntil && now < stored.Deadline ? (new(Binding(actor, generated), message.Target, ticket, stored.FailedAttempts), now) : null;
    }

    private static async Task<bool> HoldsParentAsync(IWorkerAssignmentTransaction jobs, WorkerJobIdentity job, WorkerGeneratedChild? generated,
        CancellationToken token) =>
        generated?.Parent is not { } parent || IsChildOf(job, parent.Actor) && await jobs.HoldParentAsync(job, parent.Actor, token) == parent;

    private static bool IsChildOf(WorkerJobIdentity job, string parent) =>
        parent != job.Actor && new InstanceRef(job.Actor).ChildAddress && CreationProtocol.IsPhysicalAddress(job.Actor);

    private static async Task<(StoredJobActor Actor, StoredWorkerJob Job)?> HoldAsync(IWorkerAssignmentTransaction jobs, WorkerJobIdentity job,
        CancellationToken token) =>
        await jobs.HoldJobAsync(job, token) is { } held && Registers(held.Actor, job) ? held : null;

    /// <summary>The ticket of a job that its actor still waits for.</summary>
    private static async Task<Message?> ReadTicketAsync(IWorkerAssignmentTransaction jobs, WorkerJobIdentity job, StoredWorkerJob stored, CancellationToken token) =>
        await jobs.ReadTicketAsync(job, token) is { } message && message.Read<JobTicket>().Deadline == stored.Deadline ? message : null;

    private static bool Registers(StoredJobActor actor, WorkerJobIdentity job) =>
        JobRegistry.Read(actor.Jobs).Contains(new JobRegistration(job.Key, job.Generation));

    private static bool Waits(StoredWorkerJob stored, int priorAttempt) =>
        stored is { Slot: null, Receipt: null } && stored.AttemptNumber == priorAttempt;

    private static bool IsDue(StoredWorkerJob stored, long now) => now < stored.Deadline && !(stored.AvailableAt > now);

    private static bool IsOffered(StoredWorkerJob stored, OfferedWorkerJob offer, long now) =>
        stored.Slot is not null && stored.Attempt == offer.Attempt && stored.EnteredAt is null && now < stored.LeaseUntil;

    private static bool Matches(StoredWorkerJob stored, WorkerJobGrant grant) =>
        stored.Slot == grant.Slot && MatchesAttempt(stored, grant);

    // A released job keeps the number of its last attempt until another one gets it.
    private static bool IsLast(StoredWorkerJob stored, WorkerJobGrant grant) =>
        stored.AttemptNumber == grant.AttemptNumber && (stored.Attempt is null || stored.Attempt == grant.Attempt);

    private static bool MatchesAttempt(StoredWorkerJob stored, WorkerJobGrant grant) =>
        stored.Worker == grant.Worker && stored.Attempt == grant.Attempt && stored.AttemptNumber == grant.AttemptNumber &&
        stored.Deadline == grant.Deadline && stored.Origin == grant.Origin;

    private static bool MatchesReceipt(StoredWorkerJob stored, WorkerResultReceipt receipt, WorkerJobGrant grant, long now, byte[]? digest) =>
        now < receipt.Until && MatchesAttempt(stored, grant) && (digest is null || receipt.Digest.AsSpan().SequenceEqual(digest));

    private static bool MatchesBirth(StoredJobActor actor, WorkerGeneratedChild? generated) =>
        actor.Parent == generated?.Parent?.Actor && (generated is null || actor.Generated);

    private static WorkerCallbackBinding Binding(StoredJobActor actor, WorkerGeneratedChild? generated) =>
        new(actor.Reference, actor.Model, actor.TypeData, actor.Labels, actor.Parent, actor.Fault,
            generated is null ? null : generated with { BirthFingerprint = actor.Fingerprint });

    private static WorkerJobOrigin OwnOrigin(WorkerJobIdentity job) => new(job.Tenant, job.Partition, job.Actor, job.Creation);

    private static int FirstFreeSlot(int[] taken)
    {
        var slot = 1;
        foreach (var used in taken)
        {
            if (used != slot) break;
            slot++;
        }
        return slot;
    }

    private static byte[] Digest(string payload) => SHA256.HashData(Encoding.UTF8.GetBytes(payload));

    private static long Milliseconds(TimeSpan time, string name)
    {
        var milliseconds = checked((long)time.TotalMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(milliseconds, name);
        return milliseconds;
    }

    private static void RequireLimit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, MostPerPage);
    }

    private static void RequirePage(string tenant, int partition, WorkerJobIdentity? after, int limit)
    {
        RequireLimit(limit);
        if (after is not null && (after.Tenant != tenant || after.Partition != partition))
            throw new ArgumentException("The cursor must use the requested tenant and partition.", nameof(after));
    }
}
