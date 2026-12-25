using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    internal Task<T> InScheduleTransactionAsync<T>(Func<IRootScheduleTransaction, CancellationToken, Task<T>> work, bool writing,
        CancellationToken token) =>
        InAdmissionTransactionAsync((db, ct) => work(new ScheduleTransaction(db), ct), token, readOnly: !writing);

    // SQLite has one writer. It holds the store from its first read, so nothing here locks and no insert meets a contender.
    private sealed class ScheduleTransaction(KernelDb db) : EfScheduleTransaction(db)
    {
        public override async Task<RootIssuer> ReadIssuerAsync(CancellationToken token)
        {
            var issuer = await SqliteRootAdmission.ReadIssuerAsync(Database, token);
            return new(issuer.Key, issuer.PartitionCount);
        }

        public override async Task<bool> TryCreateRootAsync(string tenant, ScheduleRootKey key, string scheduleActorType, RootCreation root,
            CancellationToken token)
        {
            await WriteBirthAsync(tenant, root, token);
            RequireOne(await Database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_schedule" ("Tenant", "Key", "Definition", "Reference", "ActorType")
                VALUES ({tenant}, {key.Key}, {key.Definition}, {root.Reference}, {scheduleActorType})
                """, token));
            return true;
        }

        protected override async Task<bool> InsertWorkflowAsync(string tenant, RootCreation workflow, CancellationToken token)
        {
            await WriteBirthAsync(tenant, workflow, token);
            RequireOne(await Database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_schedule_lineage" ("Tenant", "Reference", "RootReference", "Retired")
                VALUES ({tenant}, {workflow.Reference}, {workflow.Reference}, false)
                """, token));
            return true;
        }

        public override Task LockControlAsync(string tenant, string key, CancellationToken token) => Task.CompletedTask;

        public override async Task EnqueueControlAsync(StoredScheduleRoot root, ScheduleControlMessage message, TimeSpan keepFor,
            CancellationToken token)
        {
            var keepUntil = checked(await ReadClockAsync(Database, token) + (long)keepFor.TotalMilliseconds);
            await EnqueueAsync(Database, root.BirthActor!, root.BirthPartition!.Value, message.Id, InboxKey.FoundationOccurrenceScope,
                message.Kind, message.Header, message.Payload, due: null, keepUntil, replyTo: null, token);
        }

        private async Task WriteBirthAsync(string tenant, RootCreation root, CancellationToken token)
        {
            var creator = root.Creator;
            var (header, payload) = root.Encode();
            RequireOne(await Database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_root" ("Tenant", "Reference", "Actor", "Partition", "Creation", "Creator", "Fingerprint", "Executable")
                VALUES ({tenant}, {root.Reference}, {creator.Target.Id}, {creator.Target.Partition}, 1, {creator.InboxKey.Id}, {root.Fingerprint},
                    {StartLabels.Executable(creator.Start)})
                """, token));
            await EnqueueAsync(Database, creator.Target.Id, creator.Target.Partition, creator.InboxKey.Id, 0, creator.Kind, header, payload,
                due: null, keepUntil: null, replyTo: null, token);
        }
    }
}
