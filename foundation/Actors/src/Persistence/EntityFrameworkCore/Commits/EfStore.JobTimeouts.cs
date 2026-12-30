using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    private PreparedRoot PrepareJobTimeout(WorkerRoot root, TurnCommit turn, TimeOutJob command)
    {
        if (!command.Covers(turn) || !turn.Consumed.All(root.Owns)) throw RootShape();
        return new(new TurnCommit(root.Actor, null, null, [], [], EncodeRootSends(root, turn.Row!, turn.Sent), [], [], null),
            new JobTimeoutCheckpoint(root, command));
    }

    /// <summary>
    /// Ends a job of a running workflow whose deadline has passed, and frees its place among the jobs that run. The commit adds the result with
    /// the other new messages, so that the owner can take it from memory.
    /// </summary>
    private sealed record JobTimeoutCheckpoint(WorkerRoot Root, TimeOutJob Decision) : QualifiedRootCheckpoint(checked(Decision.Revision + 1))
    {
        internal override async Task<bool> BindCheckpointAsync(ActorDb db, CancellationToken token)
        {
            var dialect = EngineDialect.For(db);
            await using var engine = dialect.Open(db);
            if (Decision.Deadline > db.FencedAt || await HeldWorkflow.HoldAsync(db, engine, Root, token) is not { } workflow ||
                workflow.Row.Revision != Decision.Revision ||
                !await new JobMessages(dialect, engine, Root.Actor).TryDeleteTicketAsync(Decision.Job, token)) return false;

            await OpenAssignments(engine, Root.Tenant, Root.Actor).Where(row => row.Generation == Decision.Job.Generation).ExecuteDeleteAsync(token);
            (workflow.Row.Revision, workflow.Row.WriteRevision) = (JournalRevision, JournalRevision);
            return await workflow.TrySaveAsync(token);
        }
    }
}
