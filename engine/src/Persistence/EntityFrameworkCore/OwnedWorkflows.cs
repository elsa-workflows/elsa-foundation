using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>What the owner of a partition reads of its workflows, and marks in their inboxes.</summary>
internal static class OwnedWorkflows
{
    /// <summary>The workflows with an id in <paramref name="actors"/> or a reference in <paramref name="references"/>.</summary>
    internal static async Task<List<WorkerRoot>> FindAsync(ActorFoundationDbContext engine, string[] actors, string[] references,
        CancellationToken token) =>
        [.. (await Births(engine).Where(birth => actors.Contains(birth.Actor) || references.Contains(birth.Reference))
            .ToListAsync(token)).Select(ToRoot)];

    /// <summary>The checkpoints of the workflows <paramref name="actors"/>. One that is deleted or has not run yet has none.</summary>
    internal static async Task<List<(WorkerRoot Root, RootImage Image)>> LoadAsync(ActorFoundationDbContext engine, string[] actors,
        CancellationToken token)
    {
        var rows = await (
            from birth in Births(engine)
            join workflow in engine.Set<StoredActor>() on birth.Actor equals workflow.Id
            where actors.Contains(birth.Actor) && !workflow.Retired
            select new { birth, workflow }).ToListAsync(token);
        return [.. rows.Select(row => (ToRoot(row.birth), DecodeRoot(row.workflow)))];
    }

    /// <summary>
    /// Marks the workflow's messages <paramref name="ids"/> as seen by the owner with <paramref name="epoch"/>, and when <paramref name="trial"/> is
    /// set also as tried. Returns how many are still waiting.
    /// </summary>
    internal static Task<int> MarkAsync(ActorFoundationDbContext engine, WorkerRoot root, long epoch, bool trial, long scope, string[] ids,
        CancellationToken token) =>
        engine.Set<StoredMessage>().Where(message => message.Target == root.Actor && message.Partition == root.Partition &&
                message.InboxScope == scope && ids.Contains(message.Id) && message.EventMatch == null && !message.Done)
            .ExecuteUpdateAsync(set =>
            {
                set.SetProperty(message => message.Seen, epoch);
                if (trial) set.SetProperty(message => message.Trial, epoch);
            }, token);

    private static IQueryable<RootBirthEntity> Births(ActorFoundationDbContext engine) => engine.Set<RootBirthEntity>().AsNoTracking();

    private static WorkerRoot ToRoot(RootBirthEntity birth) => new(birth.Tenant, birth.Reference, birth.Actor, birth.Partition, birth.Fingerprint);
}
