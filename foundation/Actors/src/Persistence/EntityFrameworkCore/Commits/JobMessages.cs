using Microsoft.EntityFrameworkCore;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// The messages by which the workflow <paramref name="actor"/> waits for its background jobs: a job's ticket and its deadline, and then its result.
/// They stay the same while the transaction holds the workflow's row.
/// </summary>
internal sealed class JobMessages(EngineDialect dialect, DbContext engine, string actor)
{
    private readonly int _partition = new InstanceRef(actor).Partition;

    private IQueryable<StoredMessage> All => engine.Set<StoredMessage>().Where(row => row.Partition == _partition && row.Target == actor &&
        row.InboxScope == RootTimedJobScope && row.EventMatch == null);

    private IQueryable<StoredMessage> Pending => All.Where(row => !row.Done);

    /// <summary>The ticket of a job that has not ended, or null.</summary>
    internal async Task<Message?> ReadTicketAsync(JobRegistration job, CancellationToken token)
    {
        var id = StoredJobId(InboxKey.Ticket(actor, job.Key, 1, job.Generation));
        return await Pending.AsNoTracking().SingleOrDefaultAsync(row => row.Id == id, token) is { } row
            ? DecodeRootTimedRow(WorkflowInbox.ToEngine(row)) : null;
    }

    /// <summary>
    /// Deletes the ticket of a job and its deadline. False when the job has ended. A result that the same commit has already stored stays.
    /// </summary>
    internal async Task<bool> TryDeleteTicketAsync(JobRegistration job, CancellationToken token) =>
        await Pending.Where(row => row.JobGeneration == job.Generation && row.Kind != Kinds.JobFinished).ExecuteDeleteAsync(token) == 2;

    /// <summary>Takes the result of a job. False when it is not there any more.</summary>
    internal async Task<bool> TryDeleteResultAsync(Message result, CancellationToken token)
    {
        var id = StoredJobId(result.InboxKey);
        return await Pending.Where(row => row.Id == id && row.Kind == Kinds.JobFinished).ExecuteDeleteAsync(token) == 1;
    }

    /// <summary>Ends a job: its result takes the place of its ticket and its deadline.</summary>
    internal async Task ReplaceTicketAsync(JobRegistration job, string result, CancellationToken token)
    {
        if (!await TryDeleteTicketAsync(job, token)) throw new StoreFormatException("A background job needs a ticket and a deadline until it ends.");
        var message = RootJobTicket.RecordedResult(actor, job.Key, job.Generation, result);
        var row = new StoredMessage
        {
            Id = StoredJobId(message.InboxKey), InboxScope = RootTimedJobScope, JobGeneration = job.Generation, Partition = _partition, Target = actor,
            Kind = message.Kind, Payload = result, Sender = actor
        };
        await dialect.NumberAsync(engine, [row], token);
        engine.Add(row);
        await engine.SaveChangesAsync(token);
    }

    /// <summary>Deletes what is pending for <paramref name="jobs"/>.</summary>
    internal Task DeleteAsync(JobRegistration[] jobs, CancellationToken token)
    {
        var generations = Array.ConvertAll(jobs, job => job.Generation);
        return Pending.Where(row => generations.Contains(row.JobGeneration)).ExecuteDeleteAsync(token);
    }

    /// <summary>Deletes the result on which the workflow failed, which its park kept.</summary>
    internal Task DeleteFailedResultAsync(string id, CancellationToken token) => All.Where(row => row.Id == id).ExecuteDeleteAsync(token);

    /// <summary>The jobs of <paramref name="registry"/> that go on when a workflow failed on the result <paramref name="failedResult"/>.</summary>
    internal static string? WithoutFailed(string? registry, string actor, string? failedResult) => failedResult is null ? registry
        : JobRegistry.Write(JobRegistry.Read(registry).FindAll(job => StoredJobId(InboxKey.JobResult(actor, job.Key, 1, job.Generation)) != failedResult));
}
