using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Kernel.EntityFramework;

/// <summary>What the owner of a partition reads of its workflows, and marks in their inboxes.</summary>
internal static class OwnedWorkflows
{
    /// <summary>The workflows with an id in <paramref name="actors"/> or a reference in <paramref name="references"/>, in one partition when it is set.</summary>
    internal static async Task<List<WorkerRoot>> FindAsync(ActorFoundationDbContext engine, int? partition, string[] actors, string[] references,
        CancellationToken token) =>
        [.. (await In(engine, partition).Where(birth => actors.Contains(birth.Actor) || references.Contains(birth.Reference))
            .ToListAsync(token)).Select(ToRoot)];

    /// <summary>The checkpoints of the workflows <paramref name="actors"/>, in one partition when it is set. One that is deleted or has not run yet has none.</summary>
    internal static async Task<List<(WorkerRoot Root, RootImage Image)>> LoadAsync(ActorFoundationDbContext engine, int? partition, string[] actors,
        CancellationToken token)
    {
        var rows = await (
            from birth in In(engine, partition)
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

    private static IQueryable<RootBirthEntity> In(ActorFoundationDbContext engine, int? partition)
    {
        var births = engine.Set<RootBirthEntity>().AsNoTracking();
        return partition is { } only ? births.Where(birth => birth.Partition == only) : births;
    }

    private static WorkerRoot ToRoot(RootBirthEntity birth) => new(birth.Tenant, birth.Reference, birth.Actor, birth.Partition, birth.Fingerprint);
}
