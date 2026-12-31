using System.Diagnostics;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Jobs;

/// <summary>
/// The wish of a host to run a job itself, right after the commit that creates the job. The host keeps a slot free for it, so that the commit
/// can give the job to the host at once and no worker has to look for it.
/// </summary>
/// <param name="Pool">The worker pool of the job.</param>
/// <param name="Limit">How many jobs of the workflow may run. The commit leaves the job waiting when so many run already.</param>
internal sealed record JobStart(WorkerJobIdentity Job, string Pool, string Worker, string Attempt, TimeSpan Lease, int Limit)
{
    internal long ReservedAt { get; } = Stopwatch.GetTimestamp();

    internal bool IsOf(Message ticket) => ticket.Target.Id == Job.Actor && ticket.JobGeneration == Job.Generation && ticket.Read<JobTicket>().Key == Job.Key;
}

/// <summary>A job that a commit gave to this host.</summary>
/// <param name="Work">What the host runs, or null when the workflow no longer starts the job.</param>
/// <param name="Now">The time on the store's clock.</param>
internal sealed record StartedJob(WorkerJobGrant Grant, (QueuedWorkerDispatch Dispatch, WorkerEntry Entry)? Work, long Now);
