using Elsa.Actors.Jobs;
using Elsa.Actors.Ownership;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Durable;

/// <summary>
/// A job result that the workflow takes from memory. Its worker stores the result as well when the answer is false, or takes too long.
/// </summary>
/// <param name="Save">Stores the result as a message of the workflow, for a turn that can't end the job itself.</param>
/// <param name="Reply">True once a turn that took the result is committed. False when the workflow doesn't take it from memory.</param>
internal sealed record HandedInResult(WorkerJobGrant Grant, Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> Save,
    TaskCompletionSource<bool> Reply);

// A worker of this host gives its result to the owner directly. The turn that takes it ends the job in its own commit, so that the result needs no
// commits of its own. The ticket and the attempt stay stored until then. A worker that has no answer soon stores the result too, so that it outlives
// this owner. The owner then accepts the stored one, unless a turn has already taken the result from memory: that turn ends the job in either form.
internal sealed partial class Worker
{
    private readonly record struct HandedIn(QualifiedResultOwner Owner, HandedInResult Result, JobFinished Outcome);
    private readonly Queue<HandedIn> _handedInResults = new();     // protected by _workerResultsSync

    internal Task<bool> HandInResultAsync(WorkerJobGrant grant, JobFinished outcome, FoundationSelfIssuer? issuer,
        Func<PartitionFence, CancellationToken, Task<QualifiedWorkerResult>> save, out bool queued)
    {
        queued = false;
        if (_type is not ActorAdapter adapter || !adapter.OwnsQualifiedWorkerResults(issuer) || outcome.Error == JobResultEncoding.DeadlineError)
            return Task.FromResult(false);
        lock (_workerResultsSync)
        {
            if (_workerResultsClosed || _handedInResults.Count >= _options.MaxBatch || _workerResultOwners is null ||
                !_workerResultOwners.TryGetValue(grant.Job.Partition, out var owner) || !_leaseGuard.Current(owner.Generation))
                return Task.FromResult(false);
            var result = new HandedInResult(grant, save, new(TaskCreationOptions.RunContinuationsAsynchronously));
            _handedInResults.Enqueue(new(owner, result, outcome));
            queued = true;
            return result.Reply.Task;
        }
    }

    /// <summary>Puts the results that came in since the last pass into the inboxes of their workflows.</summary>
    private void TakeHandedInResults()
    {
        lock (_turnSync)
        {
            foreach (var item in _memory.HandedInResults.ToArray())
                if (_memory.Instances.ById.TryGetValue(item.Message.Target.Id, out var slot)) WithdrawHandedInResults(slot);
            while (true)
            {
                HandedIn next;
                lock (_workerResultsSync)
                    if (!_handedInResults.TryDequeue(out next)) return;
                if (!TryTakeHandedInResult(next)) next.Result.Reply.TrySetResult(false);
            }
        }
    }

    private bool TryTakeHandedInResult(HandedIn handedIn)
    {
        var job = handedIn.Result.Grant.Job;
        // Until the owner has caught up, an older message of the workflow can still be a row that it has not read.
        if (_memory.Releasing || !_memory.Poll.CaughtUp || handedIn.Owner.Generation != _generation || _handingOver.Contains(job.Partition) ||
            !_memory.Held.TryGetValue(job.Partition, out var held) || held.Epoch != handedIn.Owner.Epoch ||
            !_memory.Instances.ById.TryGetValue(job.Actor, out var slot) || !slot.Loaded) return false;
        if (Now >= handedIn.Result.Grant.Deadline) return false;
        var message = RootJobTicket.RecordedResult(job.Actor, job.Key, job.Generation, JobResultEncoding.Payload(handedIn.Outcome));
        if (!TakesHandedInResults(slot, message) || _memory.Deliveries.ById.ContainsKey(message.InboxKey)) return false;
        Hold(message, long.MaxValue / 2 + ++_local, durable: true, marked: true);
        if (!_memory.Deliveries.ById.TryGetValue(message.InboxKey, out var item)) return false;
        item.HandedIn = handedIn.Result;
        _memory.HandedInResults.Add(item);
        return true;
    }

    /// <summary>Gives back the result of this job, which its worker has stored since. False when a turn has already taken it. Called with both locks.</summary>
    private bool TryWithdrawHandedInResult(WorkerJobIdentity job)
    {
        RefuseQueuedHandIns(queued => queued == job);
        if (_memory.HandedInResults.Find(item => item.HandedIn!.Grant.Job == job) is not { } item) return true;
        if (item.Taken) return false;
        WithdrawHandedInResult(item);
        return true;
    }

    private void WithdrawHandedInResult(Delivery item)
    {
        RemoveHandedInResult(item).Reply.TrySetResult(false);
        _memory.Deliveries.Remove(item);
        if (_memory.Instances.ById.TryGetValue(item.Message.Target.Id, out var slot))
            lock (slot) slot.Inbox.Remove(item);
    }

    private bool TakesHandedInResults(Slot slot, Message result) =>
        slot.CurrentRow is { Status: InstanceStatus.Running, Suspended: false, Cascade: null, ParkRecovery: null } row &&
        RootJobTicket.IsRecordedResult(result, row) && !Withheld(slot);

    /// <summary>Gives back the results that the workflow won't take soon, or at all.</summary>
    private void WithdrawHandedInResults(Slot slot)
    {
        foreach (var item in slot.Inbox.Where(item => item is { HandedIn: not null, Taken: false }).ToArray())
            if (item.Held || Now >= item.HandedIn!.Grant.Deadline || !TakesHandedInResults(slot, item.Message)) WithdrawHandedInResult(item);
    }

    private HandedInResult RemoveHandedInResult(Delivery item)
    {
        lock (_turnSync)
        {
            var result = item.HandedIn!;
            item.HandedIn = null;
            _memory.HandedInResults.Remove(item);
            return result;
        }
    }

    /// <summary>The job has ended: the turn that took its result is committed, or the result is stored as a message.</summary>
    private void EndHandedInResult(Delivery item)
    {
        var result = RemoveHandedInResult(item);
        ReconcileQualifiedWorkerResult(item.Message, result.Grant.Deadline);
        result.Reply.TrySetResult(true);
        // The job has left its place among those that its origin may run at once.
        if (_type is ActorAdapter adapter) Volatile.Read(ref adapter.WakeQueued)?.Invoke(result.Grant.Job.Partition);
    }

    /// <summary>The results in this batch that no turn of it ends, because the workflow failed on them.</summary>
    private static List<Delivery> HandedInToSave(List<TurnOutcome> units, List<TurnCommit> turns) =>
        [.. units.SelectMany((unit, index) => turns[index].Command is ContinueActor { EndsJob: not null } ? [] : unit.Consumed)
            .Where(item => item.HandedIn is not null)];

    /// <summary>Gives the results rows of their own, as if their workers had stored them. False when one of them can't have one any more.</summary>
    private async Task<bool> SaveHandedInResultsAsync(List<Delivery> items, long generation, CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            if (item.HandedIn is not { } result) return false;
            var partition = result.Grant.Job.Partition;
            if (!_memory.Held.TryGetValue(partition, out var held)) return false;
            try
            {
                if (await result.Save(new(partition, held.Epoch, held.Position), cancellationToken) is not { Disposition: WorkerResultDisposition.Accepted } ||
                    generation != _generation) return false;
            }
            catch (Exception) { return false; }     // the result can be stored without an answer
            EndHandedInResult(item);
        }
        return true;
    }

    // Called with the lock of the queue.
    private void RefuseQueuedHandIns(Func<WorkerJobIdentity, bool> refuses)
    {
        for (var remaining = _handedInResults.Count; remaining > 0; remaining--)
        {
            var pending = _handedInResults.Dequeue();
            if (refuses(pending.Result.Grant.Job)) pending.Result.Reply.TrySetResult(false);
            else _handedInResults.Enqueue(pending);
        }
    }
}
