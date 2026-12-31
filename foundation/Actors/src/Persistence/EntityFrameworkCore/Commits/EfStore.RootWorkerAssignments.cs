using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    /// <summary>The background jobs of this store. Prepare the owner first: only its adapter may run them.</summary>
    internal WorkerJobs WorkerJobs => new(WorkerAssignments, RootSelfIssuer);

    internal EfWorkerAssignmentStore WorkerAssignments => new(create);

    // The qualification host classifies its own work-carrier type. The provider takes its origin from
    // the authenticated creator, not from the type data, job arguments or a lookup of the original actor.
    internal Func<string, string, bool>? SharesWorkerJobOrigin { get; init; }

    /// <summary>What workers hold or wait for of the jobs of a workflow. A job whose result was accepted is not among them: it keeps its receipt.</summary>
    internal static IQueryable<WorkerAssignmentEntity> OpenAssignments(DbContext engine, string tenant, string actor)
    {
        var partition = new InstanceRef(actor).Partition;
        return engine.Set<WorkerAssignmentEntity>().Where(row => row.Tenant == tenant && row.Partition == partition && row.Actor == actor &&
            row.Creation == 1 && row.ReceiptUntil == null);
    }

    private async Task<bool> BindWorkerJobChangesAsync(ActorDb db, QualifiedRootCheckpoint? root,
        IReadOnlyList<TurnCommit> turns, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var assignments = engine.Set<WorkerAssignmentEntity>();
        var taken = await ReadTakenSlotsAsync(db, engine, root, turns, token);
        foreach (var turn in turns)
        {
            var tickets = turn.Sent.Where(message => message is { Kind: Kinds.Job, InboxScope: JobRows.Scope }).ToArray();
            if (tickets.Length == 0) continue;
            if (root is not RootCheckpoints roots) return false;
            // Promotion carries the same authenticated birth as an ordinary first checkpoint.
            var checkpoint = roots.Commands.Select(command => command is InlineRootCheckpoint promotion ? promotion.First : command)
                .SingleOrDefault(command => command is FirstRootCheckpoint first && first.Row.Id == turn.Instance ||
                    command is RootTurnCheckpoint next && next.Row.Id == turn.Instance);
            if (checkpoint is null) return false;
            var (tenant, actor, model, definition, starter) = checkpoint switch
            {
                FirstRootCheckpoint { Creator: { Start: { } start } creator } first => (first.Tenant,
                    new CreationAddress(first.Row.Id, creator.TargetCreation ?? throw new RootShapeRefusal()), start.Model, start.Definition,
                    creator is { BindFoundationChild: true, Sender: { } sender, SenderCreation: > 0 } && start.Parent is null
                        ? new CreationAddress(sender, creator.SenderCreation) : (CreationAddress?)null),
                RootTurnCheckpoint { Row: var row } next => (next.Root.Tenant, new(row.Id, row.Creation), row.Model, row.Definition,
                    row.Parent is null && next is { Inputs: [var input], Issuer: { } issuer } && FailedStart.Is(issuer, input) ? FailedStart.Starter(input) : null),
                _ => throw new RootShapeRefusal()
            };
            var partition = new InstanceRef(actor.Id).Partition;
            var origin = new WorkerJobOrigin(tenant, partition, actor.Id, actor.Creation);
            if (SharesWorkerJobOrigin?.Invoke(model, definition) == true)
            {
                if (starter is not { } shared) return false;
                origin = new(tenant, new InstanceRef(shared.Id).Partition, shared.Id, shared.Creation);
            }
            // Only the owner of the workflow gives out its first slots. Later it shares them with the workers that already have jobs of it.
            var starts = origin.Actor == actor.Id ? turn.JobStarts : [];
            var slots = new Stack<int>();
            if (starts is [{ Limit: var limit }, ..])
            {
                var other = taken[origin].ToArray();
                // Another worker takes the lowest free slot, so the highest one meets it last.
                slots = new(Enumerable.Range(1, limit).Except(other).TakeLast(limit - other.Length));
            }
            foreach (var message in tickets)
            {
                var ticket = message.Read<JobTicket>();
                var start = starts.FirstOrDefault(start => start.Job.Key == ticket.Key && start.Job.Generation == message.JobGeneration);
                var job = new WorkerAssignmentEntity
                {
                    Tenant = tenant, Partition = partition, Actor = actor.Id, Creation = actor.Creation,
                    Generation = message.JobGeneration, JobKey = DurableKeyJson.Write(ticket.Key), Deadline = ticket.Deadline ?? throw new RootShapeRefusal(),
                    OriginPartition = origin.Partition, OriginActor = origin.Actor, OriginCreation = origin.Creation,
                    Pool = ticket.Pool ?? JobPool.Default
                };
                if (start is not null && job.Deadline > db.FencedAt && slots.TryPop(out var slot))
                {
                    (job.Slot, job.Worker, job.Attempt, job.AttemptNumber, job.EnteredAt) = (slot, start.Worker, start.Attempt, 1, db.FencedAt);
                    job.LeaseUntil = Math.Min(db.FencedAt + (long)start.Lease.TotalMilliseconds, job.Deadline);
                    // Before a child runs, its host also checks its birth and its parent.
                    if (!new InstanceRef(actor.Id).ChildAddress)
                        db.StartedJobs.Add(WorkerJobs.Give(
                            new(start.Job, origin, start.Worker, start.Attempt, slot, job.AttemptNumber, job.LeaseUntil.Value, job.Deadline),
                            Binding(checkpoint), message, ticket, db.FencedAt));
                }
                assignments.Add(job);
            }
        }
        await engine.SaveChangesAsync(token);
        return true;

        static WorkerCallbackBinding Binding(QualifiedRootCheckpoint checkpoint)
        {
            var (reference, row, stored) = checkpoint switch
            {
                FirstRootCheckpoint first => (first.Reference, first.Row, first.Header),
                RootTurnCheckpoint next => (next.Root.Reference, next.Row, next.Header),
                _ => throw new RootShapeRefusal()
            };
            var header = DurableKeyJson.Read<RootHeader>(stored);
            return new(reference, header.Model, header.TypeData, header.Labels, row.Parent, row.Fault);
        }
    }

    /// <summary>The slots that are taken of the workflows whose owner starts jobs itself. A workflow in its first turn has none.</summary>
    private static async Task<ILookup<WorkerJobOrigin, int>> ReadTakenSlotsAsync(ActorDb db, DbContext engine, QualifiedRootCheckpoint? root,
        IReadOnlyList<TurnCommit> turns, CancellationToken token)
    {
        var starting = turns.Where(turn => turn.JobStarts.Count > 0).Select(turn => turn.Instance).ToHashSet();
        var origins = (root as RootCheckpoints)?.Commands.OfType<RootTurnCheckpoint>().Where(turn => starting.Contains(turn.Row.Id))
            .Select(turn => new WorkerJobOrigin(turn.Root.Tenant, turn.Root.Partition, turn.Row.Id, turn.Row.Creation)).ToArray();
        return origins is { Length: > 0 } ? await new EfWorkerAssignmentTransaction(db, engine).ReadTakenSlotsAsync(origins, token)
            : Array.Empty<int>().ToLookup(_ => default(WorkerJobOrigin)!);
    }
}
