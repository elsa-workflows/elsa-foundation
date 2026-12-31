using Elsa.Actors.Partitions;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

// One local owner endpoint. The worker's grant keeps its own identity and lifetime across owner changes.
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class QualifiedWorkerResults
{
    private sealed record Attachment(EfStore Store, WorkerResultOwner Owner, Watchdog Watchdog, Action<int> WakeLocal);
    private Attachment? _attachment;

    internal void Attach(EfStore store, WorkerResultOwner owner, Watchdog watchdog, Action<int> wakeLocal)
    {
        if (Interlocked.CompareExchange(ref _attachment, new(store, owner, watchdog, wakeLocal), null) is not null)
            throw new InvalidOperationException("The qualified result endpoint already has a workflow owner.");
    }

    internal Task<WorkerResultDisposition> SubmitAsync(WorkerJobGrant grant, JobFinished outcome,
        TimeSpan receiptRetention, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _attachment) is not { } binding || !MatchesScope(grant.Job))
            return Task.FromResult(WorkerResultDisposition.Refused);
        var disposition = binding.Store.QueueWorkerJobResultAsync(binding.Owner, grant, outcome,
            binding.Owner.Lease, receiptRetention, token, out var queued, binding.Watchdog);
        if (queued) binding.WakeLocal(grant.Job.Partition);
        return disposition;
    }

    /// <summary>
    /// Offers a result that is stored nowhere to the owner in this host. True once the workflow has taken it in a turn that is committed. After false the
    /// worker still has to store the result.
    /// </summary>
    internal Task<bool> HandInAsync(WorkerJobGrant grant, JobFinished outcome, TimeSpan receiptRetention)
    {
        if (Volatile.Read(ref _attachment) is not { } binding || !MatchesScope(grant.Job)) return Task.FromResult(false);
        var taken = binding.Store.HandInWorkerResultAsync(binding.Owner, grant, outcome, receiptRetention, binding.Watchdog, out var queued);
        if (queued) binding.WakeLocal(grant.Job.Partition);
        return taken;
    }

    internal Task<WorkerResultDisposition> AcceptStagedAsync(WorkerJobGrant grant,
        TimeSpan receiptRetention, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _attachment) is not { } binding || !MatchesScope(grant.Job))
            return Task.FromResult(WorkerResultDisposition.Refused);
        var reply = binding.Store.QueueStagedWorkerCompletionAsync(binding.Owner, grant, binding.Owner.Lease,
            receiptRetention, token, out var queued, binding.Watchdog);
        if (queued) binding.WakeLocal(grant.Job.Partition);
        return reply;
    }

    private static bool MatchesScope(WorkerJobIdentity job)
    {
        try { return new InstanceRef(job.Actor).Partition == job.Partition; }
        catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException or OverflowException) { return false; }
    }
}
