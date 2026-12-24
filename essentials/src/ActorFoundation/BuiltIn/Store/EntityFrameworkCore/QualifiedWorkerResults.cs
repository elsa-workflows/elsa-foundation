using Kernel.Runtime;

namespace Kernel.EntityFramework;

// One local owner endpoint. The worker's grant keeps its own identity and lifetime across owner changes.
internal sealed class QualifiedWorkerResults
{
    private sealed record Attachment(EfStore Store, Worker Owner, Watchdog Watchdog, Action<int> WakeLocal);
    private Attachment? _attachment;

    internal void Attach(EfStore store, Worker owner, Watchdog watchdog, Action<int> wakeLocal)
    {
        if (Interlocked.CompareExchange(ref _attachment, new(store, owner, watchdog, wakeLocal), null) is not null)
            throw new InvalidOperationException("The qualified result endpoint already has a workflow owner.");
    }

    internal Task<WorkerResultDisposition> SubmitAsync(EfStore.WorkerJobGrant grant, JobFinished outcome,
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

    internal Task<WorkerResultDisposition> AcceptStagedAsync(EfStore.WorkerJobGrant grant,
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

    internal Task<EfStore.DeferredWorkerOutcome?> RunDeferredAsync(EfStore.WorkerJobGrant grant, string worker,
        ActorAdapter adapter, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Volatile.Read(ref _attachment) is { } binding && MatchesScope(grant.Job)
            ? binding.Store.RunDeferredWorkerJobAsync(binding.Owner, grant, worker, adapter, binding.Watchdog, binding.WakeLocal, token)
            : Task.FromResult<EfStore.DeferredWorkerOutcome?>(null);
    }

    private static bool MatchesScope(EfStore.WorkerJobIdentity job)
    {
        try { return new InstanceRef(job.Actor).Partition == job.Partition; }
        catch (Exception error) when (error is FormatException or ArgumentOutOfRangeException or OverflowException) { return false; }
    }
}
