using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    /// <summary>The background jobs of this store. Prepare the owner first: only its adapter may run them.</summary>
    internal WorkerJobs WorkerJobs => new(WorkerAssignments, RootSelfIssuer);

    internal EfWorkerAssignmentStore WorkerAssignments => new(create);

    // The qualification host classifies its own work-carrier type. The provider takes its origin from
    // the authenticated creator, not from the type data, job arguments or a lookup of the original actor.
    internal Func<string, string, bool>? SharesWorkerJobOrigin { get; init; }

    private async Task<bool> BindWorkerJobChangesAsync(EngineDb db, QualifiedRootCheckpoint? root,
        IReadOnlyList<TurnCommit> turns, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var assignments = engine.Set<WorkerAssignmentEntity>();
        // A terminal checkpoint closes the executing actor's registrations, including any outstanding grants.
        // Origin siblings belong to other executing actors. Accepted acknowledgements survive this cleanup.
        if (root is RootCheckpoints checkpoints)
            foreach (var checkpoint in checkpoints.Commands.OfType<RootTurnCheckpoint>())
            {
                var actor = checkpoint.Current.Actor;
                var partition = new InstanceRef(actor.Id).Partition;
                var open = assignments.Where(row => row.Tenant == checkpoint.Tenant && row.Partition == partition &&
                    row.Actor == actor.Id && row.Creation == actor.Creation && row.ReceiptUntil == null);
                if (checkpoint.Status != InstanceStatus.Running && checkpoint.Current.Jobs is not null &&
                    checkpoint.ChildEffects?.JobPage is null)
                {
                    await open.ExecuteDeleteAsync(token);
                }
                else if (checkpoint is { TimedJob: true, Inputs: [{ Kind: Kinds.JobDeadline }, { Kind: Kinds.Job } ticket] })
                {
                    // The validated ticket carries the generation of the pair consumed by this checkpoint.
                    var expiredKey = DurableKeyJson.Write((ticket.Read<JobTicket>() ?? throw RootShape()).Key);
                    await open.Where(row => row.Generation == ticket.JobGeneration && row.JobKey == expiredKey).ExecuteDeleteAsync(token);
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
            var (tenant, actor, model, definition, starter) = checkpoint switch
            {
                FirstRootCheckpoint { Creator: { Start: { } start } creator } first => (first.Tenant,
                    new CreationAddress(first.Row.Id, creator.TargetCreation ?? throw RootShape()), start.Model, start.Definition,
                    creator is { BindFoundationChild: true, Sender: { } sender, SenderCreation: > 0 } && start.Parent is null
                        ? new CreationAddress(sender, creator.SenderCreation) : (CreationAddress?)null),
                RootTurnCheckpoint { Current: var current } next => (next.Tenant, current.Actor, current.Model, current.Definition,
                    current.Parent is null && next is { Inputs: [var input], Issue: { } issuer } && FailedStart.Is(issuer, input) ? FailedStart.Starter(input) : null),
                _ => throw RootShape()
            };
            var partition = new InstanceRef(actor.Id).Partition;
            var origin = new WorkerJobOrigin(tenant, partition, actor.Id, actor.Creation);
            if (SharesWorkerJobOrigin?.Invoke(model, definition) == true)
            {
                if (starter is not { } shared) return false;
                origin = new(tenant, new InstanceRef(shared.Id).Partition, shared.Id, shared.Creation);
            }
            foreach (var message in tickets)
            {
                var ticket = message.Read<JobTicket>();
                assignments.Add(new()
                {
                    Tenant = tenant, Partition = partition, Actor = actor.Id, Creation = actor.Creation,
                    Generation = message.JobGeneration, JobKey = DurableKeyJson.Write(ticket.Key), Deadline = ticket.Deadline ?? throw RootShape(),
                    OriginPartition = origin.Partition, OriginActor = origin.Actor, OriginCreation = origin.Creation,
                    Pool = ticket.Pool ?? JobPool.Default
                });
            }
        }
        await engine.SaveChangesAsync(token);
        return true;
    }
}
