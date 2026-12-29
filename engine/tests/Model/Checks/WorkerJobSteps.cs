using System.Text.RegularExpressions;
using System.Data.Common;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model.Checks;

/// <summary>Single steps of a background job, for checks that drive a job themselves instead of running <see cref="JobWorkers"/>.</summary>
internal static class WorkerJobSteps
{
    /// <summary>
    /// Asks for the job as it is stored now, or as it was at <paramref name="priorAttempt"/>. It skips the reads by which a worker
    /// finds a job, so that the grant alone has to refuse one that must not start.
    /// </summary>
    internal static async Task<WorkerJobGrant?> TryGrantWorkerJobAsync(this EfStore store, WorkerJobIdentity job, string worker, int limit,
        TimeSpan lease, CancellationToken token, int? priorAttempt = null)
    {
        var (binding, stored, ticket) = await ReadAsync(store, job, token);
        var dispatch = new QueuedWorkerDispatch(new(job, priorAttempt ?? stored?.AttemptNumber ?? 0), binding.Model, null, ticket?.Payload ?? "",
            binding, stored?.Deadline ?? long.MaxValue, null, stored?.Origin);
        return await store.WorkerJobs.TryGrantDispatchedWorkerJobAsync(dispatch, worker, limit, lease, token);
    }

    /// <summary>Enters the attempt and returns when it did, or null when it is refused.</summary>
    internal static async Task<long?> TryEnterWorkerJobAsync(this EfStore store, WorkerJobGrant grant, CancellationToken token) =>
        (await store.WorkerJobs.TryEnterAsync(grant, (await ReadAsync(store, grant.Job, token)).Binding, null, token)).Entered is not null
            ? (await ReadAsync(store, grant.Job, token)).Job!.EnteredAt : null;

    private static Task<(WorkerCallbackBinding Binding, StoredWorkerJob? Job, Message? Ticket)> ReadAsync(EfStore store, WorkerJobIdentity job,
        CancellationToken token) =>
        store.WorkerAssignments.ReadAsync<(WorkerCallbackBinding, StoredWorkerJob?, Message?)>(async (jobs, ct) =>
        {
            if (await jobs.ReadJobAsync(job, ct) is not var (actor, stored)) return (new("", "", "", [], null, null), null, null);
            var generated = actor.Parent is { } parent ? new WorkerGeneratedChild(actor.Fingerprint, await jobs.ReadParentAsync(job, parent, ct)) : null;
            return (new(actor.Reference, actor.Model, actor.TypeData, actor.Labels, actor.Parent, actor.Fault, generated), stored,
                await jobs.ReadTicketAsync(job, ct));
        }, token);

    /// <summary>Deletes one expired receipt of the tenant, if there is one.</summary>
    internal static async Task<bool> SweepWorkerReceiptAsync(this EfStore store, string tenant, CancellationToken token) =>
        await store.WorkerJobs.SweepWorkerReceiptsAsync(tenant, 1, token) == 1;

    /// <summary>Whether the command stores a new job.</summary>
    internal static bool AddsWorkerJob(this DbCommand command) =>
        command.Plain().Contains("INSERT INTO elsa_engine_worker_assignment ", StringComparison.Ordinal);

    /// <summary>Whether the command changes <paramref name="column"/> of a stored job.</summary>
    internal static bool UpdatesWorkerJob(this DbCommand command, string column)
    {
        // SQL Server names the table after the values.
        var update = Regex.Match(command.Plain(), @"^UPDATE (?:elsa_engine_worker_assignment\b.*?\sSET\s(.*?)|\w+\s+SET\s(.*?)\sFROM elsa_engine_worker_assignment\b.*?)\sWHERE",
            RegexOptions.Singleline);
        return (update.Groups[1].Value + update.Groups[2].Value).Contains(column + " =", StringComparison.Ordinal);
    }

    internal static async Task<WorkerResultDisposition> CommitWorkerJobResultAsync(this EfStore store, WorkerJobGrant grant, JobFinished outcome,
        PartitionFence fence, TimeSpan ownerLease, TimeSpan receiptRetention, CancellationToken token) =>
        (await store.CommitQualifiedWorkerJobResultAsync(grant, outcome, fence, ownerLease, receiptRetention, token)).Disposition;
}
