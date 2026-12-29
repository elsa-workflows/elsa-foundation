using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    public Task RequireOwnerAsync(string scheduleActorType, CancellationToken token) =>
        RootScheduleOwnerMode.RequireAsync(store.Engine, scheduleActorType, token);

    public Task<StoredScheduleRoot?> FindScheduleAsync(string tenant, string key, CancellationToken token) => (
        from schedule in store.Engine.Set<ScheduleRootEntity>()
        join born in ActorBirths.Query(store.Engine) on schedule.Reference equals born.Reference into births
        from birth in births.DefaultIfEmpty()
        where schedule.Tenant == tenant && schedule.Key == key
        select new StoredScheduleRoot(schedule.Key, schedule.Definition, schedule.Reference, schedule.ActorType, birth.Tenant, birth.Actor,
            (int?)birth.Partition, (long?)birth.Creation, birth.Creator)).SingleOrDefaultAsync(token);

    public Task CreateScheduleAsync(string tenant, ScheduleRootKey key, string scheduleActorType, RootCreation root, CancellationToken token)
    {
        store.Engine.Add(new ScheduleRootEntity
            { Tenant = tenant, Key = key.Key, Definition = key.Definition, Reference = root.Reference, ActorType = scheduleActorType });
        return CreateRootAsync(tenant, root, token);
    }

    public Task<StoredWorkflowBirth?> FindBirthAsync(string reference, bool confirmRetirement, CancellationToken token)
    {
        var lineage = store.Engine.Set<ScheduleLineageEntity>();
        return ActorBirths.Query(store.Engine).Where(birth => birth.Reference == reference)
            .Select(birth => new StoredWorkflowBirth(birth.Tenant, birth.Actor, birth.Partition, birth.Creation, birth.Creator, birth.Fingerprint,
                lineage.Any(member => member.Tenant == birth.Tenant && member.Reference == birth.Reference && member.RootReference == birth.Reference),
                confirmRetirement &&
                birth.Retired &&
                lineage.Any(member => member.Tenant == birth.Tenant && member.Reference == birth.Reference && member.RootReference == birth.Reference &&
                    member.Retired) &&
                !lineage.Any(member => member.Tenant == birth.Tenant && member.RootReference == birth.Reference && !member.Retired)))
            .SingleOrDefaultAsync(token);
    }

    public async Task<bool> TryCreateScheduledWorkflowAsync(string tenant, RootCreation workflow, CancellationToken token)
    {
        if (workflow.Creator.Start!.ExclusiveKey is { } exclusiveKey)
        {
            await ExclusiveStarts.LockAsync(store, tenant, exclusiveKey, token);
            // An occurrence that arrives again finds the workflow that it started before, which may still hold the key.
            if (await ActorBirths.Query(store.Engine).AnyAsync(birth => birth.Reference == workflow.Reference, token)) return false;
            await ExclusiveStarts.RequireAsync(store, tenant, exclusiveKey, workflow.Reference, token);
        }
        store.Engine.Add(new ScheduleLineageEntity { Tenant = tenant, Reference = workflow.Reference, RootReference = workflow.Reference });
        await CreateRootAsync(tenant, workflow, token);
        return true;
    }

    // The first control of a key has no row to hold.
    [CrossesPartitions(CrossPartitionWork.ScheduleControl)]
    public Task LockControlAsync(string tenant, string key, CancellationToken token) =>
        store.Dialect.LockKeysAsync(store.Db, [DurableKeyJson.Write(new[] { "schedule-control", tenant, key })], token);

    public Task<ScheduleControlMark?> ReadControlAsync(string tenant, string key, CancellationToken token) =>
        store.Engine.Set<ScheduleControlEntity>().Where(control => control.Tenant == tenant && control.Key == key)
            .Select(control => new ScheduleControlMark(control.Tenant, control.Key, control.Definition, control.ActorType, control.Revision,
                control.Kind, control.Fingerprint, control.Reference)).SingleOrDefaultAsync(token);

    public async Task WriteControlAsync(ScheduleControlMark next, CancellationToken token)
    {
        var control = await store.Engine.Set<ScheduleControlEntity>().SingleOrDefaultAsync(control => control.Tenant == next.Tenant && control.Key == next.Key, token);
        if (control is null)
            store.Engine.Add(control = new() { Tenant = next.Tenant, Key = next.Key, Definition = next.Definition, ActorType = next.ActorType });
        (control.Revision, control.Kind, control.Fingerprint, control.Reference) = (next.Revision, next.Kind, next.Fingerprint, next.Reference);
        await store.Engine.SaveChangesAsync(token);
    }

    public Task EnqueueControlAsync(StoredScheduleRoot root, ScheduleControlMessage message, TimeSpan keepFor, CancellationToken token) =>
        EnqueueAsync(new(message.Id, root.BirthPartition!.Value, root.BirthActor!, message.Kind, message.Header, message.Payload,
            Due: 0, KeepUntil: checked(store.Now + (long)keepFor.TotalMilliseconds), ReplyTo: null), token);
}
