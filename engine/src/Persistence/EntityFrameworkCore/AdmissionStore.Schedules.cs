using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class AdmissionStore
{
    private sealed class ScheduleTransaction(StoreTransaction store) : IRootScheduleTransaction
    {
        public Task RequireOwnerAsync(string scheduleActorType, CancellationToken token) =>
            RootScheduleOwnerMode.RequireAsync(store.Engine, scheduleActorType, token);

        public Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(store.Issuer);

        public Task<StoredScheduleRoot?> FindRootAsync(string tenant, string key, CancellationToken token) => (
            from schedule in store.Engine.Set<ScheduleRootEntity>()
            join born in store.Engine.Set<RootBirthEntity>() on schedule.Reference equals born.Reference into births
            from birth in births.DefaultIfEmpty()
            where schedule.Tenant == tenant && schedule.Key == key
            select new StoredScheduleRoot(schedule.Key, schedule.Definition, schedule.Reference, schedule.ActorType, birth.Tenant, birth.Actor,
                (int?)birth.Partition, (long?)birth.Creation, birth.Creator)).SingleOrDefaultAsync(token);

        public Task CreateRootAsync(string tenant, ScheduleRootKey key, string scheduleActorType, RootCreation root, CancellationToken token)
        {
            store.Engine.Add(new ScheduleRootEntity
                { Tenant = tenant, Key = key.Key, Definition = key.Definition, Reference = root.Reference, ActorType = scheduleActorType });
            return AdmissionStore.CreateRootAsync(store, tenant, root, token);
        }

        public Task<StoredWorkflowBirth?> FindBirthAsync(string reference, bool confirmRetirement, CancellationToken token)
        {
            var lineage = store.Engine.Set<ScheduleLineageEntity>();
            return store.Engine.Set<RootBirthEntity>().Where(birth => birth.Reference == reference)
                .Select(birth => new StoredWorkflowBirth(birth.Tenant, birth.Actor, birth.Partition, birth.Creation, birth.Creator, birth.Fingerprint,
                    lineage.Any(member => member.Tenant == birth.Tenant && member.Reference == birth.Reference && member.RootReference == birth.Reference),
                    confirmRetirement &&
                    store.Engine.Set<StoredActor>().Any(workflow => workflow.Id == birth.Actor && workflow.Partition == birth.Partition &&
                        workflow.Tenant == birth.Tenant && workflow.Reference == birth.Reference && workflow.Retired) &&
                    lineage.Any(member => member.Tenant == birth.Tenant && member.Reference == birth.Reference && member.RootReference == birth.Reference &&
                        member.Retired) &&
                    !lineage.Any(member => member.Tenant == birth.Tenant && member.RootReference == birth.Reference && !member.Retired)))
                .SingleOrDefaultAsync(token);
        }

        public async Task<bool> TryCreateWorkflowAsync(string tenant, RootCreation workflow, CancellationToken token)
        {
            if (workflow.Creator.Start!.ExclusiveKey is { } exclusiveKey)
            {
                await ExclusiveStarts.LockAsync(store, tenant, exclusiveKey, token);
                // An occurrence that arrives again finds the workflow that it started before, which may still hold the key.
                if (await store.Engine.Set<RootBirthEntity>().AnyAsync(birth => birth.Reference == workflow.Reference, token)) return false;
                await ExclusiveStarts.RequireAsync(store, tenant, exclusiveKey, workflow.Reference, token);
            }
            store.Engine.Add(new ScheduleLineageEntity { Tenant = tenant, Reference = workflow.Reference, RootReference = workflow.Reference });
            await AdmissionStore.CreateRootAsync(store, tenant, workflow, token);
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
            SendAsync(store, new()
            {
                Id = message.Id, InboxScope = InboxKey.FoundationOccurrenceScope, Target = root.BirthActor!, Partition = root.BirthPartition!.Value,
                Kind = message.Kind, Start = message.Header, Payload = message.Payload, KeepUntil = checked(store.Now + (long)keepFor.TotalMilliseconds)
            }, token);
    }
}
