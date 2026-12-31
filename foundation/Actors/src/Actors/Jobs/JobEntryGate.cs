namespace Elsa.Actors.Jobs;

/// <summary>
/// Whether job entry is open on this worker, and which jobs are inside their body now. It is the last of the checks a
/// job passes before it enters (<c>Worker.DriveJob</c>). A job is named here by the cancellation source of its attempt.
/// The host closes entry when it prepares to stop (<see cref="Close"/>): from then on no job enters, the jobs inside
/// are cancelled, and the task of the close ends when the last has left. The host opens entry again once it has
/// stopped (<see cref="Reopen"/>), so the worker can serve the host's next run.
/// <para>
/// A job that was submitted before a close must not enter after entry has reopened: its callback may still wait in a
/// scheduler queue from before the stop. So each close of open entry starts a new epoch. A job reads the epoch when
/// it is submitted and enters only in that epoch. A job submitted while entry is closed reads the new epoch, so the
/// epoch does not keep it out once entry has reopened.
/// </para>
/// <para>
/// The gate lives as long as the worker. A reset of the worker does not touch it: a job that entered in an earlier
/// period of ownership may still be inside its body, and a close waits for it too. Every operation but the read of the
/// epoch takes the gate's own lock, so jobs, the worker and the host may call it from any thread. The gate takes no
/// other lock and runs no caller's code while it holds its own: a close that waits continues on another thread.
/// </para>
/// </summary>
internal sealed class JobEntryGate
{
    private readonly object _sync = new();
    private readonly HashSet<CancellationTokenSource> _inside = [];
    private TaskCompletionSource? _drained;     // not null while entry is closed; done when no job is inside
    private long _epoch;

    /// <summary>The current epoch, for a job to keep when it is submitted. Read without the lock.</summary>
    public long Epoch => Volatile.Read(ref _epoch);

    /// <summary>
    /// The job enters unless entry is closed or was closed since the job was submitted in
    /// <paramref name="submittedInEpoch"/>. A job that entered must call <see cref="Exit"/> when it leaves its body.
    /// </summary>
    public bool TryEnter(CancellationTokenSource attempt, long submittedInEpoch)
    {
        lock (_sync)
        {
            if (_drained is not null || submittedInEpoch != _epoch) return false;
            _inside.Add(attempt);
            return true;
        }
    }

    /// <summary>The job has left its body. When it was the last one inside closed entry, the wait of the close ends.</summary>
    public void Exit(CancellationTokenSource attempt)
    {
        lock (_sync)
        {
            _inside.Remove(attempt);
            if (_inside.Count == 0) _drained?.TrySetResult();
        }
    }

    /// <summary>
    /// Close entry and cancel the jobs inside. The call does not wait for them: the task it returns ends when they have
    /// left and the cancellations this call started have returned, and never faults. Closing closed entry starts no new epoch; it cancels the jobs still inside again and
    /// waits for them too.
    /// </summary>
    public Task Close()
    {
        CancellationTokenSource[] inside;
        Task left;
        lock (_sync)
        {
            if (_drained is null)
            {
                Interlocked.Increment(ref _epoch);
                _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            if (_inside.Count == 0) _drained.TrySetResult();
            inside = [.. _inside];
            left = _drained.Task;
        }
        // Use asynchronous cancellation so a job's cleanup callbacks cannot hold up the close or a kill deadline.
        return Task.WhenAll(inside.Select(CancelAsync).Append(left));

        static async Task CancelAsync(CancellationTokenSource attempt)
        {
            try { await attempt.CancelAsync().ConfigureAwait(false); }
            // The owner may have committed a posted result and disposed this attempt before the publisher exited.
            catch (ObjectDisposedException) { }
            catch (AggregateException) { } // Activity cleanup cannot interrupt ownership or checkpoint bookkeeping.
        }
    }

    /// <summary>
    /// Open entry again. The host does so only after the task of its close has ended. Were a job still inside, it
    /// would stay counted for the next close, and the task of the earlier close would never end.
    /// </summary>
    public void Reopen()
    {
        lock (_sync) _drained = null;
    }
}
