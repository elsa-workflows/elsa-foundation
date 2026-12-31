using Elsa.Actors.Core;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>The host's projections join the actor delivery transaction. Only the provider commits it.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class ActorDeliverySession<TDb, TContext> : IAsyncDisposable where TDb : ActorDb where TContext : DbContext
{
    private readonly StoreTransaction _store;
    private ActorDeliverySession(StoreTransaction store) => _store = store;

    public TDb Db => (TDb)_store.Db;
    public TContext Engine => (TContext)_store.Engine;
    public long Now => _store.Now;
    public ActorIssuer Issuer => _store.Issuer;
    internal bool HasNoChanges { get => _store.HasNoChanges; set => _store.HasNoChanges = value; }

    public static Task<T> RunAsync<T>(Func<TDb> create, Func<ActorDeliverySession<TDb, TContext>, CancellationToken, Task<T>> work,
        CancellationToken token, bool readOnly, CancellationToken? caller, OwnerWake? wake) =>
        StoreTransaction.RunAsync(create, (transaction, ct) => work(new(transaction), ct), token, readOnly, caller,
            db => wake?.Send(db.InboxWrites));

    public static async Task<ActorDeliverySession<TDb, TContext>> JoinAsync(Func<TDb> create, SharedStoreTransaction shared, CancellationToken token) =>
        new(await StoreTransaction.JoinAsync(create, SharedTransactions.Open(shared), token));

    public ValueTask DisposeAsync() => _store.DisposeAsync();

    public async Task<int> VerifyAsync(CancellationToken token)
    {
        await StoreIssuer.RequirePartitionsAsync(_store.Dialect, Engine, Issuer.PartitionCount, token);
        await WorkerAssignmentIndexCheck.RequireInstalledAsync(Db, token);
        return Issuer.PartitionCount;
    }

    public Task<long> ReadClockAsync(CancellationToken token) => _store.Dialect.ReadTimeAsync(Db, token);

    [CrossesPartitions(CrossPartitionWork.ScheduleControl)]
    public Task LockScheduleControlAsync(string[] keys, CancellationToken token) => _store.Dialect.LockKeysAsync(Db, keys, token);

    [CrossesPartitions(CrossPartitionWork.EventStartRegistration)]
    public Task LockEventRegistrationAsync(string[] keys, CancellationToken token) => _store.Dialect.LockKeysAsync(Db, keys, token);

    [CrossesPartitions(CrossPartitionWork.EventPublication)]
    public Task LockEventPublicationAsync(string[] keys, CancellationToken token) => _store.Dialect.LockKeysAsync(Db, keys, token);

    [CrossesPartitions(CrossPartitionWork.RetentionPolicy)]
    public Task LockRetentionPolicyAsync(string[] keys, CancellationToken token) => _store.Dialect.LockKeysAsync(Db, keys, token);

    public Task<string?> ClaimExclusiveAsync(string tenant, string reference, string key, CancellationToken token) =>
        ExclusiveStarts.ClaimAsync(_store, tenant, reference, key, token);
    public Task LockExclusiveAsync(string tenant, string key, CancellationToken token) => ExclusiveStarts.LockAsync(_store, tenant, key, token);
    public Task RequireExclusiveAsync(string tenant, string key, string reference, CancellationToken token) =>
        ExclusiveStarts.RequireAsync(_store, tenant, key, reference, token);

    public Task<StoredRetentionPolicy?> FindRetentionPolicyAsync(string tenant, bool hold, CancellationToken token) =>
        new RetirementRows(_store).FindRetentionPolicyAsync(tenant, hold, token);
    public Task WriteRetentionPolicyAsync(string tenant, StoredRetentionPolicy next, CancellationToken token) =>
        new RetirementRows(_store).WriteRetentionPolicyAsync(tenant, next, token);

    public Task<long> CountEndedAsync(string tenant, string actorType, InstanceStatus status, long? after, long until, CancellationToken token) =>
        new RetirementRows(_store).CountEndedAsync(tenant, actorType, status, after, until, token);
    public Task<IReadOnlyList<EndedRoot>> ReadEndedAsync(string tenant, InstanceStatus status, long until, ActorRetentionCursor? from,
        int limit, CancellationToken token) => new RetirementRows(_store).ReadEndedAsync(tenant, status, until, from, limit, token);
    public IAsyncEnumerable<IdleRoot> ReadIdleAsync(string tenant, IEnumerable<string> actors, CancellationToken token) =>
        new RetirementRows(_store).ReadIdleAsync(tenant, actors, token);
    public Task<int> DeleteIdleAsync(string tenant, IReadOnlyDictionary<string, long> seen, CancellationToken token) =>
        new RetirementRows(_store).DeleteIdleAsync(tenant, seen, token);

    public Task EnqueuePublicationAsync(PublicationInfo ticket, long? receiptUntil, CancellationToken token)
    {
        var row = new RootPublicEventTicket(ticket.Id, ticket.Target, ticket.QualifiedKey, ticket.EventId, ticket.Incarnation,
            ticket.Occurrence, receiptUntil).NewMessage();
        return TargetTransaction.SendAsync(Db, Engine, [row], token);
    }

    public Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token) =>
        Engine.Set<StartReceiptEntity>()
            .Where(receipt => receipt.Tenant == tenant && receipt.Operation == operationDigest && receipt.Until >= Now)
            .Select(receipt => receipt.Reference).SingleOrDefaultAsync(token);

    public async Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token)
    {
        var exclusiveKey = root.Creator.Start!.ExclusiveKey;
        // A repeated start gets the workflow that it created before, also when that one still holds the key.
        if (exclusiveKey is not null) await ExclusiveStarts.LockAsync(_store, tenant, exclusiveKey, token);
        var receipt = await _store.Dialect.Hold<StartReceiptEntity>(Engine, "\"Tenant\" = {0} AND \"Operation\" = {1}", tenant, operationDigest)
            .SingleOrDefaultAsync(token);
        if (receipt?.Until >= Now) return receipt.Reference;
        if (exclusiveKey is not null) await ExclusiveStarts.RequireAsync(_store, tenant, exclusiveKey, root.Reference, token);

        if (receipt is null) Engine.Add(receipt = new() { Tenant = tenant, Operation = operationDigest });
        (receipt.Reference, receipt.Until) = (root.Reference, checked(Now + (long)keepFor.TotalMilliseconds));
        await CreateRootAsync(tenant, root, token);
        return null;
    }

    /// <summary>Writes the birth of a workflow and its first message, together with what else changed in the transaction.</summary>
    public async Task CreateRootAsync(string tenant, RootCreation root, CancellationToken token)
    {
        var creator = root.Creator;
        var (header, payload) = root.Encode();
        Engine.Add(new RootBirthEntity
        {
            Tenant = tenant, Reference = root.Reference, Actor = creator.Target.Id, Partition = creator.Target.Partition, Creation = 1,
            Creator = creator.InboxKey.Id, FirstRevision = 1, Fingerprint = root.Fingerprint, Executable = StartLabels.Executable(creator.Start!)
        });
        await TargetTransaction.SendAsync(Db, Engine, [new()
        {
            Id = creator.InboxKey.Id, Target = creator.Target.Id, Partition = creator.Target.Partition, Kind = creator.Kind, Start = header,
            Payload = payload, Due = creator.Due ?? 0, ReplyTo = creator.ReplyTo
        }], token);
    }
}
