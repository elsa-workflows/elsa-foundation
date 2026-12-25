using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

/// <summary>The messages by which an actor waits for a background job: its ticket and its deadline, and then its result.</summary>
public sealed partial class EfStore
{
    /// <summary>Holds the ticket and the deadline of a job whose actor runs. Null when they are not both there.</summary>
    internal static async Task<Message?> HoldOpenTicketAsync(KernelDb db, WorkerJobIdentity job, long due, CancellationToken token)
    {
        var live = await RootLiveJobStatements.For(db).ReadLiveAsync(db, job.Actor, job.Partition, job.Generation, token);
        var deadline = RootJobTicket.Deadline(job.Actor, job.Key, job.Generation, due);
        var ids = JobMembership(job.Actor, new(job.Key, job.Generation), paired: true);
        if (live is not [var beforeDeadline, var beforeTicket] || beforeDeadline.Seq >= beforeTicket.Seq ||
            beforeDeadline.Id != ids.Deadline || beforeTicket.Id != ids.Ticket || DecodeRootTimedRow(beforeDeadline) != deadline)
            return null;
        var original = DecodeRootTimedRow(beforeTicket);
        return original.Read<JobTicket>() is { } ticket && ticket.Key == job.Key && ticket.Deadline == due ? original : null;
    }

    /// <summary>As <see cref="HoldOpenTicketAsync"/>, for a parked actor. Its park protects the two messages.</summary>
    internal static async Task<Message?> HoldParkedTicketAsync(KernelDb db, WorkerJobIdentity job, StoredJobActor actor, long due,
        CancellationToken token)
    {
        if (actor.ParkedJobs is not { } proof || ParkedRegistry(WithoutConsumedJob(actor.Jobs, job.Actor, actor.ParkedResult)) is not { } jobs ||
            ReadParkedMembership(proof, job.Actor, jobs) is not { } members ||
            members.SingleOrDefault(member => member.Generation == job.Generation) is not { Ticket: not null } member)
            return null;

        var statements = RootLiveJobStatements.For(db);
        var rows = await statements.ReadLiveAsync(db, job.Actor, job.Partition, job.Generation, token);
        if (rows is not [var beforeDeadline, var ticket] || beforeDeadline.Due != due ||
            !TryReadParkedMember(rows, job.Actor, actor.Model, new(job.Key, job.Generation), member))
            return null;
        var references = await statements.ReadLiveMetadataAsync(db, job.Actor, job.Partition, job.Generation, token);
        return DescribeLiveRootJob(references) is { Ids: [var protectedTicket, var protectedDeadline] } &&
            protectedTicket == member.Ticket && protectedDeadline == member.Deadline ? DecodeRootTimedRow(ticket) : null;
    }

    /// <summary>Replaces the held ticket and deadline by the job's result.</summary>
    internal static async Task ReplaceTicketWithResultAsync(KernelDb db, WorkerJobIdentity job, bool parked, string payload, CancellationToken token)
    {
        var member = JobMembership(job.Actor, new(job.Key, job.Generation), paired: true);
        var result = EncodeRootTimedJob(RootJobTicket.RecordedResult(job.Actor, job.Key, job.Generation, payload), job.Generation);
        if (!(parked
                ? await ExchangeProtectedParkedResultAsync(db, job.Partition, job.Actor, member, result, token)
                : await DeleteRootTimedRowsAsync(db, new(job.Actor, job.Creation), [member.Deadline!, member.Ticket!], token) &&
                    await InsertRecordedTimedResultAsync(db, job.Partition, job.Actor, result, token) == 1))
            throw new StoreFormatException("The messages of a background job changed while they were held.");
    }
}
