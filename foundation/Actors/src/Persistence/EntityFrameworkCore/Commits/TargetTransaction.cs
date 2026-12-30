using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed class TargetTransaction(StoreTransaction store) : IMessageTransaction, IOperatorTransaction
{
    public Task<long> ReadClockAsync(CancellationToken token) => store.Dialect.ReadTimeAsync(store.Db, token);

    public Task<ActorIssuer> ReadIssuerAsync(CancellationToken token) => Task.FromResult(store.Issuer);

    /// <summary>Writes inbox rows and any other staged changes in the caller's transaction.</summary>
    internal static Task SendAsync(ActorDb db, DbContext engine, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        db.InboxWrites.UnionWith(messages.Select(message => message.Partition));
        return EngineDialect.For(db).SaveMessagesAsync(engine, messages, token);
    }

    internal static StoredMessage ToMessage(InboxRow row) => new()
    {
        Id = row.Id, InboxScope = InboxKey.OccurrenceScope, Target = row.Target, Partition = row.Partition, Kind = row.Kind,
        Start = row.Header, Payload = row.Payload, Due = row.Due, KeepUntil = row.KeepUntil, ReplyTo = row.ReplyTo
    };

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

    public Task EnqueueAsync(InboxRow row, CancellationToken token) => SendAsync(store.Db, store.Engine, [ToMessage(row)], token);

    public Task<bool> HasMessageReceiptAsync(string reference, string digest, CancellationToken token) =>
        store.Engine.Set<DirectReceiptEntity>()
            .AnyAsync(receipt => receipt.Reference == reference && receipt.Operation == digest && receipt.Until >= store.Now, token);

    public async Task<long?> TryAddMessageReceiptAsync(string reference, string digest, long windowMs, CancellationToken token)
    {
        var receipt = await store.Dialect.Hold<DirectReceiptEntity>(store.Engine, "\"Reference\" = {0} AND \"Operation\" = {1}", reference, digest)
            .SingleOrDefaultAsync(token);
        if (receipt?.Until >= store.Now) return null;
        if (receipt is null) store.Engine.Add(receipt = new() { Reference = reference, Operation = digest });
        return receipt.Until = checked(store.Now + windowMs);
    }

    public Task<string?> ReadCommandReceiptAsync(string tenant, string digest, CancellationToken token) =>
        store.Engine.Set<OperatorReceiptEntity>()
            .Where(receipt => receipt.Tenant == tenant && receipt.Operation == digest && receipt.Until >= store.Now)
            .Select(receipt => receipt.Reference).SingleOrDefaultAsync(token);

    public async Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token) =>
        (await ParkReader.ReadFailedDeliveryAsync(store.Db, tenant, reference, park, token))?.Proof;

    public async Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token)
    {
        var partition = new InstanceRef(root.Id).Partition;
        return await store.Engine.Set<StoredMessage>()
            .Where(message => message.Target == root.Id && message.Partition == partition && !message.Done && message.ReplyTo != null &&
                message.InboxScope == InboxKey.OccurrenceScope && message.Id.StartsWith(OperatorEnvelope.OccurrencePrefix))
            .Select(message => message.Seq).Take(limit).CountAsync(token) == limit;
    }

    public async Task<long?> TryAddCommandReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token)
    {
        var receipt = await store.Dialect.Hold<OperatorReceiptEntity>(store.Engine, "\"Tenant\" = {0} AND \"Operation\" = {1}", tenant, digest)
            .SingleOrDefaultAsync(token);
        if (receipt?.Until >= store.Now) return null;
        if (receipt is null) store.Engine.Add(receipt = new() { Tenant = tenant, Operation = digest });
        receipt.Reference = reference;
        return receipt.Until = checked(store.Now + windowMs);
    }
}
