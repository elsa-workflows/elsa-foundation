using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class AdmissionStore
{
    /// <summary>Starts in the open transaction <paramref name="store"/>.</summary>
    internal sealed class StartTransaction(StoreTransaction store) : IProtectedStartTransaction
    {
        public Task<RootIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(store.Issuer);

        public Task<long> ReadClockAsync(CancellationToken token) => store.Dialect.ReadTimeAsync(store.Db, token);

        public Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token) =>
            store.Engine.Set<StartReceiptEntity>()
                .Where(receipt => receipt.Tenant == tenant && receipt.Operation == operationDigest && receipt.Until >= store.Now)
                .Select(receipt => receipt.Reference).SingleOrDefaultAsync(token);

        public async Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token)
        {
            var exclusiveKey = root.Creator.Start!.ExclusiveKey;
            // A repeated start gets the workflow that it created before, also when that one still holds the key.
            if (exclusiveKey is not null) await ExclusiveStarts.LockAsync(store, tenant, exclusiveKey, token);
            var receipt = await store.Dialect.Hold<StartReceiptEntity>(store.Engine, "\"Tenant\" = {0} AND \"Operation\" = {1}", tenant, operationDigest)
                .SingleOrDefaultAsync(token);
            if (receipt?.Until >= store.Now) return receipt.Reference;
            if (exclusiveKey is not null) await ExclusiveStarts.RequireAsync(store, tenant, exclusiveKey, root.Reference, token);

            if (receipt is null) store.Engine.Add(receipt = new() { Tenant = tenant, Operation = operationDigest });
            (receipt.Reference, receipt.Until) = (root.Reference, checked(store.Now + (long)keepFor.TotalMilliseconds));
            await CreateRootAsync(store, tenant, root, token);
            return null;
        }

        public Task<string?> FindEventStartedAsync(string tenant, string target, StartSpec start, bool settling, CancellationToken token) =>
            RootEventStarts.CheckTargetAsync(store, tenant, target, start, settling, token);

        public Task SettleEventAsync(string tenant, string target, StartSpec start, PreparedRootStart prepared, CancellationToken token) =>
            RootEventStarts.SettleAsync(store, tenant, target, start, prepared, token);

        public Task DropEventAsync(string tenant, string target, CancellationToken token) => RootEventStarts.DropAsync(store, tenant, target, token);

        public Task RecordPreparationAsync(PreparedRootStart prepared, string? executable, CancellationToken token) =>
            PreparedStarts.RecordAsync(store.Engine, prepared, executable, token);

        public Task<bool> TryRemovePreparationAsync(PreparedRootStart prepared, CancellationToken token) =>
            PreparedStarts.TryRemoveAsync(store.Engine, prepared, token);

        public Task<int> RemoveExpiredPreparationsAsync(string tenant, long now, CancellationToken token) =>
            PreparedStarts.RemoveExpiredAsync(store.Engine, tenant, now, token);

        public Task<bool> IsBornAsync(PreparedRootStart prepared, CancellationToken token) => PreparedStarts.IsBornAsync(store.Engine, prepared, token);

        public Task<RootStartProof> ReadProofAsync(PreparedRootStart prepared, CancellationToken token) =>
            PreparedStarts.ReadProofAsync(store.Engine, prepared, token);

        public Task<bool> HasLiveExecutableAsync(string tenant, string executable, CancellationToken token) =>
            PreparedStarts.HasLiveExecutableAsync(store.Engine, tenant, executable, token);

        public Task<PreparedRootResponse?> ReadResponseAsync(PreparedRootStart prepared, string key, CancellationToken token) =>
            EfStore.ReadRetainedRootResponseAsync(store.Engine, prepared, key, token);
    }

    /// <summary>Writes the birth of a workflow and its first message, together with what else changed in the transaction.</summary>
    private static async Task CreateRootAsync(StoreTransaction store, string tenant, RootCreation root, CancellationToken token)
    {
        var creator = root.Creator;
        var (header, payload) = root.Encode();
        store.Engine.Add(new RootBirthEntity
        {
            Tenant = tenant, Reference = root.Reference, Actor = creator.Target.Id, Partition = creator.Target.Partition, Creation = 1,
            Creator = creator.InboxKey.Id, FirstRevision = 1, Fingerprint = root.Fingerprint, Executable = StartLabels.Executable(creator.Start!)
        });
        await SendAsync(store, new()
        {
            Id = creator.InboxKey.Id, Target = creator.Target.Id, Partition = creator.Target.Partition, Kind = creator.Kind, Start = header,
            Payload = payload, Due = creator.Due ?? 0, ReplyTo = creator.ReplyTo
        }, token);
    }

    /// <summary>Puts a message in an inbox, together with what else changed in the transaction.</summary>
    private static Task SendAsync(StoreTransaction store, StoredMessage message, CancellationToken token) =>
        RootEventAdmission.SendAsync(store.Db, store.Engine, [message], token);
}
