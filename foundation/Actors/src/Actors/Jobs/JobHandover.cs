using System.Collections.Concurrent;
using Elsa.Actors.Durable;
using Elsa.Actors.Inbox;

namespace Elsa.Actors.Jobs;

/// <summary>
/// Where a job that runs in the Worker's own process, not on a job worker, hands its outcome to the Worker, and
/// where it is decided whether that outcome still counts. The Worker holds the message that asks for the job as a
/// <c>Delivery</c>, the job's ticket. An outcome is what an attempt at the job ended with once it ran: the job's
/// result, or that one of the Worker's checks kept the job from beginning. The attempt may end on another thread
/// than the one the Worker works on, so the job may publish its outcome (<see cref="Publish"/>) at the moment the
/// Worker finds the job's deadline due (<see cref="CloseDueDeadlines"/>) or begins to take the job back
/// (<see cref="TryBeginWithdrawal"/>). The handover puts these in one order with its lock, and the first one
/// decides:
/// <list type="bullet">
/// <item>A result that was published first stays: the deadline is not closed and the job is not withdrawn while the
/// result waits here for the Worker.</item>
/// <item>Once the deadline has closed or the withdrawal has begun, an outcome for that ticket is refused.</item>
/// </list>
/// <para>
/// What was decided is kept on the ticket, in <c>Delivery.WithdrawingJob</c> and <c>Delivery.JobDeadlineClosed</c>.
/// The handover sets both under its lock and never clears them. The Worker reads them elsewhere without this lock,
/// the withdrawal mark also where a job is about to begin, which may be on another thread, and clears that mark
/// once the commit that takes the job back has landed (<c>Worker.CommitAsync</c>).
/// </para>
/// <para>
/// Each period of ownership has its own handover (<c>WorkerMemory</c>): when the Worker loses ownership, it
/// replaces its memory. A job keeps the handover of the period it began in, so a job that outlives that period
/// publishes to a handover that the Worker no longer receives from. The clock and the observation numbers are the
/// Worker's and are the same in every period. The Worker numbers what it observes, a message when it first holds
/// it and a job's outcome when it is published, and compares these numbers to tell which came first
/// (<c>InputOrder</c>).
/// </para>
/// <para>
/// <see cref="Publish"/> and <see cref="PublishSchedulerRefusal"/> may be called from any thread. The other
/// operations are the Worker's, and rely on the Worker like the other parts of its memory:
/// <see cref="CloseDueDeadlines"/> changes the held deliveries it is given and sets a mark that the Worker reads
/// without this lock. While the handover holds its lock it calls the clock and the counter it was given and, in
/// <see cref="CloseDueDeadlines"/>, the held deliveries, and no other code of the caller's.
/// </para>
/// </summary>
internal sealed class JobHandover(Func<long> clock, Func<long> nextObservation)
{
    private readonly object _sync = new();

    // What was published, in that order. The Worker takes from it, and a scheduler's refusal is added, without the
    // lock: the lock orders an outcome against a deadline and a withdrawal, not the queue's own operations.
    private readonly ConcurrentQueue<JobPublication> _published = new();

    /// <summary>Nothing that was published waits for the Worker. Read without the lock.</summary>
    public bool IsEmpty => _published.IsEmpty;

    /// <summary>
    /// The job's attempt has ended: with <paramref name="result"/>, or without the job beginning (null). The
    /// outcome is refused when the job is being withdrawn, when its deadline has closed, or when the clock has reached
    /// <paramref name="deadline"/>. Otherwise it waits for the Worker with the time read here and the next observation
    /// number. The time is read, the number is taken and the outcome is added in one step, so outcomes published at
    /// the same moment wait in the order of their numbers. A refused outcome takes no number.
    /// <paramref name="deadline"/> is the deadline the job was started with, which the ticket carries too.
    /// <paramref name="slot"/> and <paramref name="attempt"/> go to the Worker with the outcome: it drops an outcome
    /// whose attempt is no longer the ticket's or was cancelled, whose ticket it no longer holds, or whose instance
    /// is at another creation.
    /// </summary>
    /// <returns>Whether the outcome was accepted.</returns>
    public bool Publish(Delivery ticket, Slot slot, CancellationToken attempt, Message? result, long? deadline)
    {
        lock (_sync)
        {
            var at = clock();
            if (ticket.WithdrawingJob || ticket.JobDeadlineClosed || deadline is { } due && at >= due) return false;
            _published.Enqueue(new(ticket, slot, attempt, result, at, nextObservation()));
        }
        return true;
    }

    /// <summary>
    /// The scheduler rejected the job's attempt. That is not an outcome, because no attempt ran: the handover
    /// always accepts it, and it waits for the Worker without a time and without an observation number.
    /// </summary>
    public void PublishSchedulerRefusal(Delivery ticket, Slot slot, CancellationToken attempt) =>
        _published.Enqueue(new(ticket, slot, attempt, null, 0, 0, SchedulerRejected: true));

    /// <summary>Take what has waited longest, if anything waits.</summary>
    public bool TryReceive([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out JobPublication publication) =>
        _published.TryDequeue(out publication);

    /// <summary>
    /// Begin to take the job back: its outcome is refused for as long as the ticket keeps the withdrawal mark. The
    /// withdrawal does not begin when the job is already being withdrawn, when its deadline has closed, or when a
    /// result of the job waits for the Worker. An outcome without a result does not stand in the way.
    /// </summary>
    /// <returns>Whether this call began the withdrawal. The caller then cancels the job.</returns>
    public bool TryBeginWithdrawal(Delivery ticket)
    {
        lock (_sync)
        {
            if (ticket.WithdrawingJob || ticket.JobDeadlineClosed || HasWaitingResult(ticket)) return false;
            ticket.WithdrawingJob = true;
            return true;
        }
    }

    /// <summary>
    /// Check the timed jobs among <paramref name="held"/>, the deliveries of this handover's own period, against
    /// one reading of the clock. The lock orders the check only against jobs that publish here. A job whose deadline is
    /// later than that reading is left alone, and so is a job that is being withdrawn. Every other job stops being a
    /// timed job. Of those, one that has completed or that a turn or a commit has taken needs nothing more, one whose
    /// result waits for the Worker keeps its deadline open, and for the rest the deadline closes: from here on their
    /// outcome is refused.
    /// </summary>
    /// <returns>
    /// The reading of the clock, the jobs whose deadline this call closed, and whether a job that was due has a result
    /// waiting, which the Worker must receive before it checks deadlines again.
    /// </returns>
    public (long Cutoff, List<Delivery> Closed, bool ResultWaits) CloseDueDeadlines(HeldDeliveries held)
    {
        var closed = new List<Delivery>();
        var resultWaits = false;
        lock (_sync)
        {
            var now = clock();
            foreach (var timed in held.TimedJobs.Where(item => item.JobDeadline <= now).ToArray())
            {
                if (timed.WithdrawingJob) continue;
                held.RemoveTimedJob(timed);
                if (timed.CompletedJob || timed.Taken) continue;
                if (HasWaitingResult(timed))
                {
                    resultWaits = true;
                    continue;
                }
                timed.JobDeadlineClosed = true;
                closed.Add(timed);
            }
            return (now, closed, resultWaits);
        }
    }

    private bool HasWaitingResult(Delivery ticket) => _published.Any(item => item.Ticket == ticket && item.Result is not null);
}
