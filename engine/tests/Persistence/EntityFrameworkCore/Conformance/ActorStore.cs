using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Lets the actors of the tests use the store of a host. They have no tenant, so the store itself only commits what they do: this adds
/// their messages and reads them, their state and their waits. They have no events, which a host keeps per tenant.
/// </summary>
internal sealed class ActorStore(EfStore store, Func<EngineDb> open) : IWorkerStore
{
    public Func<long>? FoundationClock => store.FoundationClock;
    public bool PhysicalRetirementAvailable => store.PhysicalRetirementAvailable;
    public bool OwnedSetsAvailable => store.OwnedSetsAvailable;

    public ValueTask<int?> PartitionCountAsync(CancellationToken cancellationToken = default) => store.PartitionCountAsync(cancellationToken);
    public ValueTask<ClusterView> HeartbeatAsync(string node, TimeSpan window, CancellationToken cancellationToken = default) => store.HeartbeatAsync(node, window, cancellationToken);
    public ValueTask<NodeBeat> NodeHeartbeatAsync(string node, TimeSpan lease, TimeSpan window, CancellationToken cancellationToken = default) => store.NodeHeartbeatAsync(node, lease, window, cancellationToken);
    public ValueTask<Lease?> TakeAsync(int partition, string node, TimeSpan lease, CancellationToken cancellationToken = default) => store.TakeAsync(partition, node, lease, cancellationToken);
    public ValueTask<OwnedLease> TakeAsync(IReadOnlyCollection<int> partitions, string node, TimeSpan lease, CancellationToken cancellationToken = default) => store.TakeAsync(partitions, node, lease, cancellationToken);
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, CancellationToken cancellationToken = default) => store.RetakeAsync(partition, node, epoch, lease, cancellationToken);
    public ValueTask<Lease?> RetakeAsync(int partition, string node, long epoch, TimeSpan lease, bool countDeaths, CancellationToken cancellationToken = default) => store.RetakeAsync(partition, node, epoch, lease, countDeaths, cancellationToken);
    public ValueTask ReleaseAsync(int partition, long epoch, CancellationToken cancellationToken = default) => store.ReleaseAsync(partition, epoch, cancellationToken);
    public ValueTask ReleaseAsync(IReadOnlyCollection<PartitionFence> owned, CancellationToken cancellationToken = default) => store.ReleaseAsync(owned, cancellationToken);
    public ValueTask<Committed> CommitAsync(CommitBatch batch, CancellationToken cancellationToken = default) => store.CommitAsync(batch, cancellationToken);
    public ValueTask<IReadOnlyList<JournalRow>> ReadJournalAsync(int partition, long after, int take, CancellationToken cancellationToken = default) => store.ReadJournalAsync(partition, after, take, cancellationToken);
    public ValueTask<int> SweepAsync(CancellationToken cancellationToken = default) => store.SweepAsync(cancellationToken);

    public async ValueTask<bool> AddAsync(Message message, CancellationToken cancellationToken = default)
    {
        Kinds.RequireApplicationSend(message.Kind);
        message = message.AsOrdinary();
        CreationProtocol.RejectUnsupported(message);
        // When another client adds the message at the same time, the transaction runs again and finds it.
        return await StoreTransaction.RunAsync(open, async (transaction, token) =>
        {
            var key = message.InboxKey;
            var engine = transaction.Engine;
            if (await engine.Set<Schema.EntityFrameworkCore.Entities.MessageEntity>().AnyAsync(row => row.Id == key.Id && row.InboxScope == key.Scope, token))
                return false;
            var row = new Schema.EntityFrameworkCore.Entities.MessageEntity
            {
                Id = key.Id, InboxScope = key.Scope, EventMatch = EfStore.MatchBytes(key.Match), JobGeneration = message.JobGeneration,
                Partition = message.Target.Partition, Target = message.Target.Id, Kind = message.Kind, Payload = message.Payload, Sender = message.Sender,
                Start = message.Start is null ? null : Json.Write(message.Start), Due = message.Due ?? 0, KeepUntil = message.KeepUntil, ReplyTo = message.ReplyTo
            };
            await transaction.Dialect.NumberAsync(engine, [row], token);
            engine.Add(row);
            await engine.SaveChangesAsync(token);
            return true;
        }, cancellationToken);
    }

    public ValueTask<Polled> PollAsync(int partition, long epoch, TimeSpan horizon, int limit, CancellationToken cancellationToken = default) =>
        PollAsync([new(partition, epoch, 0)], horizon, limit, cancellationToken);

    public async ValueTask<Polled> PollAsync(IReadOnlyCollection<PartitionFence> owned, TimeSpan horizon, int limit, CancellationToken cancellationToken = default)
    {
        StoreBatchRules.RequireDistinct(owned);
        await using var snapshot = await StoreSnapshot.OpenAsync(open, cancellationToken);
        var due = checked(snapshot.Now + (long)horizon.TotalMilliseconds);
        var found = new List<Schema.EntityFrameworkCore.Entities.MessageEntity>();
        // A query per epoch, because the owner of many partitions has most of them at the same one.
        foreach (var epoch in owned.GroupBy(fence => fence.Epoch))
        {
            var partitions = epoch.Select(fence => fence.Partition).ToArray();
            found.AddRange(await snapshot.Engine.Set<Schema.EntityFrameworkCore.Entities.MessageEntity>().AsNoTracking()
                .Where(row => partitions.Contains(row.Partition) && row.Seen < epoch.Key && !row.Done && row.Due <= due)
                .OrderBy(row => row.Seq).Take(limit).ToListAsync(cancellationToken));
        }
        return new([.. found.OrderBy(row => row.Seq).Take(limit).Select(ToMessage)], snapshot.Now);
    }

    public async ValueTask<IReadOnlyList<InstanceRow>> LoadAsync(IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default)
    {
        await using var db = open();
        var rows = await db.Instances.AsNoTracking().Where(row => ids.Contains(row.Id)).ToListAsync(cancellationToken);
        return [.. rows.Select(row => StoredState.Restore(new(row.Id, row.Model, row.Definition, row.Status, row.State, row.Revision, row.Parent, row.Fault,
            row.Jobs, row.History, row.Suspended, row.Children, row.StateVersion, Retired: row.Retired, CustomHandles: row.CustomHandles)
            { NextJobGeneration = row.NextJobGeneration }))];
    }

    public async ValueTask<IReadOnlyList<SubscriptionRow>> FindSubscriptionsAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var db = open();
        return await db.Subscriptions.AsNoTracking().Where(row => row.Key == key).Select(row => new SubscriptionRow(row.Key, row.Actor, row.Wait, null))
            .ToListAsync(cancellationToken);
    }

    // A worker asks after each new wait whether its event came first.
    public ValueTask<IReadOnlyList<EventRoute>> KeptMatchesAsync(IReadOnlyList<SubscriptionRow> waits, CancellationToken cancellationToken = default) => new([]);

    public ValueTask<EventAcceptance> AddEventAsync(EventDelivery delivery, CancellationToken cancellationToken = default) => store.AddEventAsync(delivery, cancellationToken);
    public ValueTask PublishAsync(EventRow @event, CancellationToken cancellationToken = default) => store.PublishAsync(@event, cancellationToken);
    public ValueTask SubscribeAsync(SubscriptionRow subscription, CancellationToken cancellationToken = default) => store.SubscribeAsync(subscription, cancellationToken);
    public ValueTask<IReadOnlyList<EventRow>> FindEventsAsync(IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default) => store.FindEventsAsync(keys, cancellationToken);
    public ValueTask<IReadOnlyList<EventRoute>> PublishedMatchesAsync(EventRow published, CancellationToken cancellationToken = default) => store.PublishedMatchesAsync(published, cancellationToken);

    private static Stored ToMessage(Schema.EntityFrameworkCore.Entities.MessageEntity row) => new(
        new Message(row.Id, new InstanceRef(row.Target), row.Kind, row.Payload, row.Sender, row.Start is null ? null : Json.Read<StartSpec>(row.Start),
            row.Due == 0 ? null : row.Due, row.KeepUntil, row.ReplyTo) { JobGeneration = row.JobGeneration }
            .WithInboxScope(row.InboxScope, row.EventMatch is null ? null : System.Text.Encoding.UTF8.GetString(row.EventMatch)),
        row.Seq, row.Seen, row.Attempts, row.Trial);
}
