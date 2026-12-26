using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    /// <summary>
    /// Saves the result of a job that ended while its workflow is parked. The workflow itself does not change, and receives the result once it is resumed.
    /// </summary>
    private sealed record ParkedTimedJobCheckpoint(WorkerRoot Root, ParkedRootJobCompletion Winner) : QualifiedRootCheckpoint(0)
    {
        internal override async Task<bool> BindCheckpointAsync(EngineDb db, CancellationToken token)
        {
            var dialect = EngineDialect.For(db);
            await using var engine = dialect.Open(db);
            if (await HeldWorkflow.HoldAsync(db, engine, Root, token) is not { Row: { ParkAt: not null, ParkClearing: null } row } ||
                row.Revision != Winner.Revision) return false;

            var (original, result, endedAt) = Winner.Completion;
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
