namespace Kernel.Durable;

internal enum WorkerResultDisposition { Refused, Accepted, AlreadyAccepted }

internal readonly record struct QualifiedWorkerResult(WorkerResultDisposition Disposition,
    Committed? Commit = null, Message? Recorded = null, long Deadline = 0, bool FenceRefused = false);

public sealed partial class Worker
{
    private sealed record WorkerResultRequest(int Partition, long Epoch,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> Commit,
        TaskCompletionSource<WorkerResultDisposition> Reply, CancellationToken Caller);

    // Shutdown must not wait for the owner lock, which may be held in authored code. When both locks are needed,
    // take the owner lock first and never run authored code or check the provider under this queue lock.
    private readonly object _workerResultsSync = new();
    private readonly Queue<WorkerResultRequest> _workerResults = new();
    private WorkerResultRequest? _acceptingWorkerResult;
    private volatile bool _workerResultsClosed;

    private bool HasWorkerResults
    {
        get
        {
            if (_type is not ActorAdapter { UsesWorkerAssignments: true }) return false;
            lock (_workerResultsSync) return _workerResults.Count != 0;
        }
    }

    internal Task<WorkerResultDisposition> QueueQualifiedWorkerResultAsync(int partition, FoundationSelfIssuer? issuer,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> commit, CancellationToken cancellationToken, out bool queued)
    {
        queued = false;
        cancellationToken.ThrowIfCancellationRequested();
        if (_workerResultsClosed) return Task.FromResult(WorkerResultDisposition.Refused);
        TaskCompletionSource<WorkerResultDisposition> reply;
        lock (_turnSync)
        {
            if (_type is not ActorAdapter adapter || !adapter.OwnsQualifiedWorkerResults(issuer) || _releasing ||
                _handingOver.Contains(partition) || !_held.TryGetValue(partition, out var held) || !CanStartWork)
                return Task.FromResult(WorkerResultDisposition.Refused);
            lock (_workerResultsSync)
            {
                if (_workerResultsClosed || _workerResults.Count >= _options.MaxBatch)
                    return Task.FromResult(WorkerResultDisposition.Refused);
                reply = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _workerResults.Enqueue(new(partition, held.Epoch, commit, reply, cancellationToken));
                _woken = true;
                queued = true;
            }
        }
        return reply.Task.WaitAsync(cancellationToken);
    }

    // The host can stop between passes. This closes only the submission queue, never the owner's state or fence.
    internal void CloseQualifiedWorkerResults(bool killed)
    {
        lock (_workerResultsSync)
        {
            _workerResultsClosed = true;
            RefusePendingWorkerResults(null);
            if (killed) _acceptingWorkerResult?.Reply.TrySetException(UncertainWorkerResult());
        }
    }

    private async Task AcceptQualifiedWorkerResultAsync(CancellationToken cancellationToken)
    {
        if (_polling || _queue.Count != 0 || _flushing) return;
        WorkerResultRequest request;
        PartitionFence fence;
        long generation;
        lock (_turnSync)
        {
            if (!LeaseUsable()) return;
            lock (_workerResultsSync)
            {
                if (_acceptingWorkerResult is not null || !_workerResults.TryDequeue(out var pending)) return;
                request = pending;
                if (request.Caller.IsCancellationRequested)
                {
                    request.Reply.TrySetCanceled(request.Caller);
                    return;
                }
                if (_releasing || _handingOver.Contains(request.Partition) || !_held.TryGetValue(request.Partition, out var held) ||
                    held.Epoch != request.Epoch)
                {
                    request.Reply.TrySetResult(WorkerResultDisposition.Refused);
                    return;
                }
                generation = _generation;
                fence = new(request.Partition, held.Epoch, held.Position);
                _acceptingWorkerResult = request;
                _flushing = true;
            }
        }

        try
        {
            var receipt = await request.Commit(fence, cancellationToken);
            if (receipt.FenceRefused)
            {
                lock (_workerResultsSync) request.Reply.TrySetResult(WorkerResultDisposition.Refused);
                await FailAsync([], generation, cancellationToken);
                return;
            }
            lock (_turnSync)
            {
                if (generation != _generation || !_held.TryGetValue(fence.Partition, out var held) || held.Epoch != fence.Epoch || !LeaseUsable())
                {
                    lock (_workerResultsSync) request.Reply.TrySetException(UncertainWorkerResult());
                    return;
                }
                if (receipt.Commit is { Landed: true } landed && receipt.Recorded is { } recorded)
                {
                    // The inbox sequence moved during acceptance. No workflow journal or partition position moved.
                    Observe(landed.Now);
                    ReconcileQualifiedWorkerResult(recorded, receipt.Deadline);
                    _woken = true;
                }
                lock (_workerResultsSync) request.Reply.TrySetResult(receipt.Disposition);
            }
        }
        catch (Exception error)
        {
            lock (_workerResultsSync) request.Reply.TrySetException(error);
            await FailAsync([], generation, cancellationToken);
        }
        finally
        {
            lock (_turnSync)
            {
                lock (_workerResultsSync)
                    if (ReferenceEquals(_acceptingWorkerResult, request)) _acceptingWorkerResult = null;
                if (generation == _generation) _flushing = false;
            }
        }
    }

    private void ReconcileQualifiedWorkerResult(Message result, long due)
    {
        var actor = result.Target.Id;
        var job = result.Read<JobFinished>();
        var deadline = RootJobTicket.Deadline(actor, job.Key, result.JobGeneration, due);
        if (_items.TryGetValue(deadline.InboxKey, out var timer) && timer.Message.WithoutTicketAuthority() == deadline)
            Forget(timer);
        var ticket = InboxKey.Ticket(actor, job.Key, result.TargetCreation!.Value, result.JobGeneration);
        _behind.Remove(deadline.InboxKey);
        _behind.Remove(ticket);
        if (_items.TryGetValue(ticket, out var original) && original.Message is { Kind: Kinds.Job } message &&
            message.Target == result.Target && message.TargetCreation == result.TargetCreation && message.JobGeneration == result.JobGeneration &&
            message.Read<JobTicket>() is { } admitted && admitted.Key == job.Key && admitted.Deadline == due && admitted.Timer == deadline.Id)
            Forget(original);
    }

    // Called with the ownership lock. Only an in-flight reply may have lost its acceptance acknowledgement.
    private void RefuseLostWorkerResults(IReadOnlySet<int>? partitions = null)
    {
        lock (_workerResultsSync)
        {
            if (_acceptingWorkerResult is { } accepting && (partitions is null || partitions.Contains(accepting.Partition)))
            {
                accepting.Reply.TrySetException(UncertainWorkerResult());
                _acceptingWorkerResult = null;
            }
            RefusePendingWorkerResults(partitions);
        }
    }

    private void RefusePendingWorkerResults(IReadOnlySet<int>? partitions)
    {
        for (var remaining = _workerResults.Count; remaining > 0; remaining--)
        {
            var pending = _workerResults.Dequeue();
            if (partitions is null || partitions.Contains(pending.Partition)) pending.Reply.TrySetResult(WorkerResultDisposition.Refused);
            else _workerResults.Enqueue(pending);
        }
    }

    private static StoreException UncertainWorkerResult() => new(Failure.Unknown, "Ownership ended before the worker result acknowledgement.");
}
