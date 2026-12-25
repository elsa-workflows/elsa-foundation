using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private const string RootWorkerAssignmentsTable = "elsa_engine_worker_assignment";

    /// <summary>The background jobs of this store. Prepare the owner first: only its adapter may run them.</summary>
    internal WorkerJobs WorkerJobs => new(WorkerAssignments, RootSelfIssuer);

    internal EfWorkerAssignmentStore WorkerAssignments => new(create);

    // The qualification host classifies its own work-carrier type. The provider takes its origin from
    // the authenticated creator, not from the type data, job arguments or a lookup of the original actor.
    internal Func<string, string, bool>? SharesWorkerJobOrigin { get; init; }

    private async Task<bool> BindWorkerJobChangesAsync(KernelDb db, QualifiedRootCheckpoint? root,
        IReadOnlyList<TurnCommit> turns, CancellationToken token)
    {
        // A terminal checkpoint closes the executing actor's registrations, including any outstanding grants.
        // Origin siblings belong to other executing actors. Accepted acknowledgements survive this cleanup.
        if (root is RootCheckpoints checkpoints)
            foreach (var checkpoint in checkpoints.Commands.OfType<RootTurnCheckpoint>())
            {
                var actor = checkpoint.Current.Actor;
                var partition = new InstanceRef(actor.Id).Partition;
                if (checkpoint.Status != InstanceStatus.Running && checkpoint.Current.Jobs is not null &&
                    checkpoint.ChildEffects?.JobPage is null)
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        DELETE FROM "elsa_engine_worker_assignment"
                        WHERE "Tenant" = {checkpoint.Tenant} AND "Partition" = {partition} AND "Actor" = {actor.Id} AND "Creation" = {actor.Creation}
                            AND "ReceiptUntil" IS NULL
                        """, token);
                }
                else if (checkpoint is { TimedJob: true, Inputs: [{ Kind: Kinds.JobDeadline }, { Kind: Kinds.Job } ticket] })
                {
                    // The validated ticket carries the generation of the pair consumed by this checkpoint.
                    var expiredKey = DurableKeyJson.Write((ticket.Read<JobTicket>() ?? throw RootShape()).Key);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        DELETE FROM "elsa_engine_worker_assignment"
                        WHERE "Tenant" = {checkpoint.Tenant} AND "Partition" = {partition} AND "Actor" = {actor.Id} AND "Creation" = {actor.Creation}
                            AND "Generation" = {ticket.JobGeneration} AND "JobKey" = {expiredKey} AND "ReceiptUntil" IS NULL
                        """, token);
                }
            }
        foreach (var turn in turns)
        {
            var tickets = turn.Sent.Where(message => message is { Kind: Kinds.Job, InboxScope: RootTimedJobScope }).ToArray();
            if (tickets.Length == 0) continue;
            if (root is not RootCheckpoints roots) return false;
            // Promotion carries the same authenticated birth as an ordinary first checkpoint.
            var checkpoint = roots.Commands.Select(command => command is InlineRootCheckpoint promotion ? promotion.First : command)
                .SingleOrDefault(command => command is FirstRootCheckpoint first && first.Row.Id == turn.Instance ||
                    command is RootTurnCheckpoint next && next.Current.Actor.Id == turn.Instance);
            if (checkpoint is null) return false;
            var (tenant, actor, creator) = checkpoint switch
            {
                FirstRootCheckpoint first => (first.Tenant, new CreationAddress(first.Row.Id, first.Creator.TargetCreation ?? throw RootShape()), first.Creator),
                RootTurnCheckpoint next => (next.Tenant, next.Current.Actor, null),
                _ => throw RootShape()
            };
            var partition = new InstanceRef(actor.Id).Partition;
            var origin = new WorkerJobOrigin(tenant, partition, actor.Id, actor.Creation);
            if (creator?.Start is { } start && SharesWorkerJobOrigin?.Invoke(start.Model, start.Definition) == true)
            {
                if (creator is not { BindFoundationChild: true, Sender: { } sender, SenderCreation: > 0 } || start.Parent is not null)
                    return false;
                origin = new(tenant, new InstanceRef(sender).Partition, sender, creator.SenderCreation);
            }
            foreach (var message in tickets)
            {
                var ticket = message.Read<JobTicket>();
                if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "elsa_engine_worker_assignment" ("Tenant", "Partition", "Actor", "Creation", "Generation", "JobKey", "Deadline",
                        "OriginPartition", "OriginActor", "OriginCreation", "Pool")
                    VALUES ({tenant}, {partition}, {actor.Id}, {actor.Creation}, {message.JobGeneration}, {DurableKeyJson.Write(ticket.Key)}, {ticket.Deadline},
                        {origin.Partition}, {origin.Actor}, {origin.Creation}, {ticket.Pool ?? JobPool.Default}) ON CONFLICT DO NOTHING
                    """, token) != 1) return false;
            }
        }
        return true;
    }
}
