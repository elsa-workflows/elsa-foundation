using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryStore
{
    private abstract class TargetTransaction(StoreTransaction store) : IRootTargetTransaction
    {
        private protected StoreTransaction Store => store;

        public Task<long> ReadClockAsync(CancellationToken token) => store.Dialect.ReadTimeAsync(store.Db, token);

        public Task<CreationAddress?> FindRootAsync(string tenant, string reference, bool exclusive, CancellationToken token)
        {
            var births = exclusive
                ? store.Dialect.Hold<RootBirthEntity>(store.Engine, "\"Reference\" = {0}", reference)
                : store.Engine.Set<RootBirthEntity>().Where(birth => birth.Reference == reference);
            return births.Where(birth => birth.Tenant == tenant && birth.Creation == 1)
                .Select(birth => new CreationAddress(birth.Actor, birth.Creation)).SingleOrDefaultAsync(token);
        }

        public async Task<RootTarget?> LockTargetAsync(CreationAddress root, string tenant, string reference, CancellationToken token) => (await
            store.Dialect.HoldShared<StoredActor>(store.Engine, "\"Id\" = {0}", root.Id)
                .Where(workflow => workflow.Tenant == tenant && workflow.Reference == reference && !workflow.Retired)
                .Select(workflow => new RootTargetRow((InstanceStatus)workflow.Status, workflow.Suspended, workflow.TerminalRevision, workflow.TerminalAt,
                    workflow.ParkRevision, workflow.ParkAt, workflow.ParkClearing != null))
                .SingleOrDefaultAsync(token))?.Read();

        public Task<bool> LockPendingCreatorAsync(CreationAddress root, CancellationToken token) =>
            store.Dialect.HoldShared<StoredMessage>(store.Engine, "\"InboxScope\" = 0 AND \"Id\" = {0}", "root:" + root.Id)
                .Where(message => !message.Done).Select(message => message.Seq).AnyAsync(token);

        public Task EnqueueAsync(InboxRow row, CancellationToken token) => SendAsync(store.Db, store.Engine, [new()
        {
            Id = row.Id, InboxScope = InboxKey.FoundationOccurrenceScope, Target = row.Target, Partition = row.Partition, Kind = row.Kind,
            Start = row.Header, Payload = row.Payload, Due = row.Due, KeepUntil = row.KeepUntil, ReplyTo = row.ReplyTo
        }], token);
    }

    private sealed class MessageTransaction(StoreTransaction store) : TargetTransaction(store), IMessageTransaction
    {
        public Task<bool> HasReceiptAsync(string reference, string digest, CancellationToken token) =>
            Store.Engine.Set<DirectReceiptEntity>()
                .AnyAsync(receipt => receipt.Reference == reference && receipt.Operation == digest && receipt.Until >= Store.Now, token);

        public async Task<long?> TryAddReceiptAsync(string reference, string digest, long windowMs, CancellationToken token)
        {
            var receipt = await Store.Dialect.Hold<DirectReceiptEntity>(Store.Engine, "\"Reference\" = {0} AND \"Operation\" = {1}", reference, digest)
                .SingleOrDefaultAsync(token);
            if (receipt?.Until >= Store.Now) return null;
            if (receipt is null) Store.Engine.Add(receipt = new() { Reference = reference, Operation = digest });
            return receipt.Until = checked(Store.Now + windowMs);
        }
    }

    private sealed class OperatorTransaction(StoreTransaction store) : TargetTransaction(store), IOperatorTransaction
    {
        public Task<FoundationReadCursor> ReadSelectionCursorAsync(CancellationToken token) => Task.FromResult(FoundationReadCursor.For(Store.Issuer));

        public Task<string?> ReadReceiptAsync(string tenant, string digest, CancellationToken token) =>
            Store.Engine.Set<OperatorReceiptEntity>()
                .Where(receipt => receipt.Tenant == tenant && receipt.Operation == digest && receipt.Until >= Store.Now)
                .Select(receipt => receipt.Reference).SingleOrDefaultAsync(token);

        public async Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token) =>
            (await ParkReader.ReadFailedDeliveryAsync(Store.Db, tenant, reference, park, token))?.Proof;

        public async Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token)
        {
            var partition = new InstanceRef(root.Id).Partition;
            return await Store.Engine.Set<StoredMessage>()
                .Where(message => message.Target == root.Id && message.Partition == partition && !message.Done && message.ReplyTo != null &&
                    message.InboxScope == InboxKey.FoundationOccurrenceScope && message.Id.StartsWith(OperatorEnvelope.OccurrencePrefix))
                .Select(message => message.Seq).Take(limit).CountAsync(token) == limit;
        }

        public async Task<long?> TryAddReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token)
        {
            var receipt = await Store.Dialect.Hold<OperatorReceiptEntity>(Store.Engine, "\"Tenant\" = {0} AND \"Operation\" = {1}", tenant, digest)
                .SingleOrDefaultAsync(token);
            if (receipt?.Until >= Store.Now) return null;
            if (receipt is null) Store.Engine.Add(receipt = new() { Tenant = tenant, Operation = digest });
            receipt.Reference = reference;
            return receipt.Until = checked(Store.Now + windowMs);
        }
    }
}
