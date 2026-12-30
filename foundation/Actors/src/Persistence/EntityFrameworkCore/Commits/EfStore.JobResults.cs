using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private PreparedRoot PrepareJobResult(WorkerRoot root, TurnCommit turn, RecordJobResult command)
    {
        if (!command.Covers(turn) || !turn.Consumed.All(root.Owns)) throw RootShape();
        return new(new TurnCommit(root.Actor, null, null, [], [], EncodeRootSends(root, turn.Row!, turn.Sent), [], [], null),
            new JobResultCheckpoint(root, command));
    }

    /// <summary>
    /// Records how a job of a running workflow ended, and frees its place among the jobs that run. The commit adds the result with the other
    /// new messages, so that the owner can take it from memory.
    /// </summary>
    private sealed record JobResultCheckpoint(WorkerRoot Root, RecordJobResult Decision) : QualifiedRootCheckpoint(checked(Decision.Revision + 1))
    {
        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token)
        {
            var dialect = EngineDialect.For(db);
            await using var engine = dialect.Open(db);
            if (await HeldWorkflow.HoldAsync(db, engine, Root, token) is not { } workflow || workflow.Row.Revision != Decision.Revision ||
                await new JobMessages(dialect, engine, Root.Actor).TakeTicketAsync(Decision.Job, token) is not { } ticket) return false;

            var ended = Decision.Completion is { } completion
                ? ticket == completion.Ticket.WithoutTicketAuthority()
                : ticket.Read<JobTicket>().Deadline == Decision.Deadline && Decision.Deadline <= db.FencedAt;
            if (!ended) return false;
            await OpenAssignments(engine, Root.Tenant, Root.Actor).Where(row => row.Generation == Decision.Job.Generation).ExecuteDeleteAsync(token);
            (workflow.Row.Revision, workflow.Row.WriteRevision) = (JournalRevision, JournalRevision);
            return await workflow.TrySaveAsync(token);
        }
    }

    /// <summary>
    /// Saves the result of a job that ended while its workflow is parked. The workflow itself does not change, and receives the result once it is resumed.
    /// </summary>
    private sealed record ParkedTimedJobCheckpoint(WorkerRoot Root, SaveParkedJobResult Decision) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token)
        {
            var dialect = EngineDialect.For(db);
            await using var engine = dialect.Open(db);
            if (await HeldWorkflow.HoldAsync(db, engine, Root, token) is not { Row: { ParkAt: not null, ParkClearing: null } row } ||
                row.Revision != Decision.Revision) return false;

            var (original, result, endedAt) = Decision.Job;
            var ticket = original.Read<JobTicket>();
            var job = new JobRegistration(ticket.Key, original.JobGeneration);
            var messages = new JobMessages(dialect, engine, Root.Actor);
            if (endedAt >= ticket.Deadline || !FoundationMetadataLimits.FitsContent(result.Payload) ||
                await messages.ReadTicketAsync(job, token) != original.WithoutTicketAuthority()) return false;
            await messages.ReplaceTicketAsync(job, result.Payload!, token);
            return true;
        }
    }
}
