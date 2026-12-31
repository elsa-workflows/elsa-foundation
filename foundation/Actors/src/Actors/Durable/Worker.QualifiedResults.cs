using Elsa.Actors.Ownership;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

internal enum WorkerResultDisposition { Refused, Accepted, AlreadyAccepted }

internal readonly record struct QualifiedWorkerResult(WorkerResultDisposition Disposition,
    Committed? Commit = null, Message? Recorded = null, long Deadline = 0, bool FenceRefused = false);

internal sealed partial class Worker
{
    private readonly record struct QualifiedResultOwner(long Epoch, long Generation);
    private sealed record WorkerResultRequest(WorkerJobIdentity Job, QualifiedResultOwner Owner,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> Commit,
        TaskCompletionSource<WorkerResultDisposition> Reply, CancellationToken Caller);

    // Shutdown must not wait for the owner lock, which may be held in authored code. When both locks are needed,
    // take the owner lock first and never run authored code or check the provider under this queue lock.
    private readonly object _workerResultsSync = new();
    private readonly Queue<WorkerResultRequest> _workerResults = new();
    private Dictionary<int, QualifiedResultOwner>? _workerResultOwners;
    private WorkerResultRequest? _acceptingWorkerResult;
    private bool _workerResultsClosed;

    private int WaitingWorkerResults
    {
        get
        {
            if (_type is not ActorAdapter { HoldsRoots: true }) return 0;
            lock (_workerResultsSync) return _workerResults.Count + _handedInResults.Count;
        }
    }

    internal Task<WorkerResultDisposition> QueueQualifiedWorkerResultAsync(WorkerJobIdentity job, FoundationSelfIssuer? issuer,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> commit, CancellationToken cancellationToken, out bool queued)
    {
        queued = false;
        cancellationToken.ThrowIfCancellationRequested();
        if (_type is not ActorAdapter adapter || !adapter.OwnsQualifiedWorkerResults(issuer))
            return Task.FromResult(WorkerResultDisposition.Refused);

        QualifiedResultOwner owner;
        lock (_workerResultsSync)
            if (_workerResultsClosed || _workerResultOwners is null || !_workerResultOwners.TryGetValue(job.Partition, out owner))
                return Task.FromResult(WorkerResultDisposition.Refused);
        if (!_leaseGuard.MayStartWork(owner.Generation, ownsAtAdmission: true))
            return Task.FromResult(WorkerResultDisposition.Refused);

        TaskCompletionSource<WorkerResultDisposition> reply;
        lock (_workerResultsSync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_workerResultsClosed || _workerResults.Count >= _options.MaxBatch || !_leaseGuard.Current(owner.Generation) ||
                _workerResultOwners is null || !_workerResultOwners.TryGetValue(job.Partition, out var current) || current != owner)
                return Task.FromResult(WorkerResultDisposition.Refused);
            reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _workerResults.Enqueue(new(job, owner, commit, reply, cancellationToken));
            _woken = true;
            queued = true;
        }
        return reply.Task.WaitAsync(cancellationToken);
    }

    // Called with the owner lock. Only the epoch and worker generation are published to submitting threads.
    private void PublishQualifiedResultOwner(int partition, long epoch)
    {
        if (_type is not ActorAdapter { HoldsRoots: true } || _memory.Releasing || _handingOver.Contains(partition)) return;
        lock (_workerResultsSync)
            if (!_workerResultsClosed)
                (_workerResultOwners ??= [])[partition] = new(epoch, _generation);
    }

    private void WithdrawQualifiedResultOwners(IReadOnlyCollection<int>? partitions = null)
    {
        if (_type is not ActorAdapter { HoldsRoots: true }) return;
        lock (_workerResultsSync) RemoveQualifiedResultOwners(partitions);
    }

    private void RemoveQualifiedResultOwners(IReadOnlyCollection<int>? partitions)
    {
        if (_workerResultOwners is null) return;
        if (partitions is null) _workerResultOwners.Clear();
        else foreach (var partition in partitions) _workerResultOwners.Remove(partition);
    }

    // The host can stop between passes. This closes only the submission queue, never the owner's state or fence.
    internal void CloseQualifiedWorkerResults(bool killed)
    {
        lock (_workerResultsSync)
        {
            _workerResultsClosed = true;
            RemoveQualifiedResultOwners(null);
            RefusePendingWorkerResults(null);
            if (killed) _acceptingWorkerResult?.Reply.TrySetException(UncertainWorkerResult());
        }
    }

    /// <returns>Whether the owner may take the next result in the same pass.</returns>
    private async Task<bool> TryAcceptWorkerResultAsync(CancellationToken cancellationToken)
    {
        if (_memory.Poll.InFlight || _memory.CommitQueue.Count != 0 || _memory.Flushing) return false;
        WorkerResultRequest request;
        PartitionFence fence;
        long generation;
        lock (_turnSync)
        {
            if (!LeaseUsable()) return false;
            lock (_workerResultsSync)
            {
                if (_acceptingWorkerResult is not null || !_workerResults.TryDequeue(out var pending)) return false;
                request = pending;
                if (request.Caller.IsCancellationRequested)
                {
                    request.Reply.TrySetCanceled(request.Caller);
                    return true;
                }
                if (_memory.Releasing || _handingOver.Contains(request.Job.Partition) || !_memory.Held.TryGetValue(request.Job.Partition, out var held) ||
                    held.Epoch != request.Owner.Epoch || _generation != request.Owner.Generation ||
                    !TryWithdrawHandedInResult(request.Job))
                {
                    request.Reply.TrySetResult(WorkerResultDisposition.Refused);
                    return true;
                }
                generation = _generation;
                fence = new(request.Job.Partition, held.Epoch, held.Position);
                _acceptingWorkerResult = request;
                _memory.Flushing = true;
            }
        }

        try
        {
            if (cancellationToken.IsCancellationRequested || !_leaseGuard.MayStartWork(generation, ownsAtAdmission: true))
            {
                lock (_workerResultsSync) request.Reply.TrySetResult(WorkerResultDisposition.Refused);
                return false;
            }
            var receipt = await request.Commit(fence, cancellationToken);
            if (receipt.FenceRefused)
            {
                lock (_workerResultsSync) request.Reply.TrySetResult(WorkerResultDisposition.Refused);
                await FailAsync([], generation, cancellationToken);
                return false;
            }
            lock (_turnSync)
            {
                if (generation != _generation || !_memory.Held.TryGetValue(fence.Partition, out var held) || held.Epoch != fence.Epoch || !LeaseUsable())
                {
                    lock (_workerResultsSync) request.Reply.TrySetException(UncertainWorkerResult());
                    return false;
                }
                if (receipt.Commit is { Landed: true } landed && receipt.Recorded is { } recorded)
                {
                    // The inbox sequence moved during acceptance. No workflow journal or partition position moved.
                    Observe(landed.Now);
                    ReconcileQualifiedWorkerResult(recorded, receipt.Deadline);
                    _woken = true;
                }
                lock (_workerResultsSync) request.Reply.TrySetResult(receipt.Disposition);
                return true;
            }
        }
        catch (Exception error)
        {
            lock (_workerResultsSync) request.Reply.TrySetException(error);
            await FailAsync([], generation, cancellationToken);
            return false;
        }
        finally
        {
            lock (_turnSync)
            {
                lock (_workerResultsSync)
                    if (ReferenceEquals(_acceptingWorkerResult, request)) _acceptingWorkerResult = null;
                if (generation == _generation) _memory.Flushing = false;
            }
        }
    }

    private void ReconcileQualifiedWorkerResult(Message result, long due)
    {
        var actor = result.Target.Id;
        var job = result.Read<JobFinished>();
        var deadline = RootJobTicket.Deadline(actor, job.Key, result.JobGeneration, due);
        if (_memory.Deliveries.ById.TryGetValue(deadline.InboxKey, out var timer) && timer.Message.WithoutTicketAuthority() == deadline)
            Forget(timer);
        var ticket = InboxKey.Ticket(actor, job.Key, result.TargetCreation!.Value, result.JobGeneration);
        _memory.Poll.StopExpecting(deadline.InboxKey);
        _memory.Poll.StopExpecting(ticket);
        if (_memory.Deliveries.ById.TryGetValue(ticket, out var original) && original.Message is { Kind: Kinds.Job } message &&
            message.Target == result.Target && message.TargetCreation == result.TargetCreation && message.JobGeneration == result.JobGeneration &&
            message.Read<JobTicket>() is { } admitted && admitted.Key == job.Key && admitted.Deadline == due && admitted.Timer == deadline.Id)
            Forget(original);
    }

    // Called with the ownership lock. Only an in-flight reply may have lost its acceptance acknowledgement.
    private void RefuseLostWorkerResults(IReadOnlySet<int>? partitions = null)
    {
        lock (_workerResultsSync)
        {
            RemoveQualifiedResultOwners(partitions);
            if (_acceptingWorkerResult is { } accepting && (partitions is null || partitions.Contains(accepting.Job.Partition)))
            {
                accepting.Reply.TrySetException(UncertainWorkerResult());
                _acceptingWorkerResult = null;
            }
            RefusePendingWorkerResults(partitions);
        }
    }

    private void RefusePendingWorkerResults(IReadOnlySet<int>? partitions)
    {
        RefuseQueuedHandIns(job => partitions is null || partitions.Contains(job.Partition));
        for (var remaining = _workerResults.Count; remaining > 0; remaining--)
        {
            var pending = _workerResults.Dequeue();
            if (partitions is null || partitions.Contains(pending.Job.Partition)) pending.Reply.TrySetResult(WorkerResultDisposition.Refused);
            else _workerResults.Enqueue(pending);
        }
    }

    private static StoreException UncertainWorkerResult() => new(Failure.Unknown, "Ownership ended before the worker result acknowledgement.");
}
