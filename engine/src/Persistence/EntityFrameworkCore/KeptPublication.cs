using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>The event that a workflow failed to publish, which its park keeps. A workflow parks on the first one, so there is at most one.</summary>
internal static class KeptPublication
{
    /// <summary>Publishes the event again when the workflow is resumed, behind all other messages.</summary>
    internal static async Task PublishAgainAsync(KernelDb db, ActorFoundationDbContext engine, StoredActor workflow, CancellationToken token)
    {
        if (await ReadAsync(engine, workflow, token) is not { } row) return;
        // A database that numbers the rows itself gives a number only to a new one.
        await Find(engine, workflow).ExecuteDeleteAsync(token);
        (row.Seq, row.Done, row.KeptBy, row.Seen, row.Trial, row.Attempts) = (0, false, null, 0, 0, 0);
        await EngineDialect.For(db).NumberAsync(engine, [row], token);
        engine.Add(row);
    }

    /// <summary>Gives the event up when the workflow ends. False when it could not.</summary>
    internal static async Task<bool> AbandonAsync(KernelDb db, ActorFoundationDbContext engine, StoredActor workflow, CancellationToken token) =>
        await ReadAsync(engine, workflow, token) is not { } row ||
        await RootPublicEventTicket.Decode(WorkflowInbox.ToKernel(row)).DeadLetterAsync(db, engine, fromPark: true, token);

    private static Task<StoredMessage?> ReadAsync(ActorFoundationDbContext engine, StoredActor workflow, CancellationToken token) =>
        Find(engine, workflow).AsNoTracking().SingleOrDefaultAsync(token);

    private static IQueryable<StoredMessage> Find(ActorFoundationDbContext engine, StoredActor workflow) => engine.Set<StoredMessage>()
        .Where(row => row.Partition == workflow.Partition && row.Target == workflow.Id && row.InboxScope == RootPublicEventTicket.Scope &&
            row.Done && row.KeptBy == (short)ParkKeepReason.Consumed);
}
