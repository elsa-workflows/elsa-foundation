using System.Runtime.CompilerServices;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    // Two first changes of a tenant find no row to wait for.
    [CrossesPartitions(CrossPartitionWork.RetentionPolicy)]
    public Task LockRetentionPolicyAsync(string tenant, CancellationToken token) =>
        store.Dialect.LockKeysAsync(store.Db, ["retention-policy:" + tenant], token);

    public Task<StoredRetentionPolicy?> FindRetentionPolicyAsync(string tenant, bool hold, CancellationToken token) =>
        (hold ? store.Dialect.HoldShared<RetentionPolicyEntity>(store.Engine, "\"Tenant\" = {0}", tenant)
            : store.Engine.Set<RetentionPolicyEntity>().Where(policy => policy.Tenant == tenant))
        .Select(policy => new StoredRetentionPolicy(policy.ActorType, policy.Revision, policy.FinishedTicks, policy.CancelledTicks, policy.FaultedTicks,
            policy.Authentication)).SingleOrDefaultAsync(token);

    public async Task WriteRetentionPolicyAsync(string tenant, StoredRetentionPolicy next, CancellationToken token)
    {
        var policy = await store.Engine.Set<RetentionPolicyEntity>().SingleOrDefaultAsync(policy => policy.Tenant == tenant, token) ??
            store.Engine.Add(new RetentionPolicyEntity { Tenant = tenant }).Entity;
        (policy.ActorType, policy.Revision, policy.Authentication) = (next.ActorType, next.Revision, next.Authentication);
        (policy.FinishedTicks, policy.CancelledTicks, policy.FaultedTicks) = (next.FinishedTicks, next.CancelledTicks, next.FaultedTicks);
        await store.Engine.SaveChangesAsync(token);
    }

    public Task<long> CountEndedAsync(string tenant, string actorType, InstanceStatus status, long? after, long until, CancellationToken token)
    {
        var ended = Ended(tenant, status, until).Where(store.Dialect.HasType(actorType));
        if (after is { } start) ended = ended.Where(run => run.SortAt > start);
        return ended.LongCountAsync(token);
    }

    public async Task<IReadOnlyList<EndedRoot>> ReadEndedAsync(string tenant, InstanceStatus status, long until, ActorRetentionCursor? from, int limit,
        CancellationToken token)
    {
        var ended = Ended(tenant, status, until);
        if (from is not null)
            ended = ended.Where(run => run.SortAt >= from.EndedAt && (run.SortAt > from.EndedAt || run.Reference.CompareTo(from.Reference) > 0));
        return await ended.OrderBy(run => run.SortAt).ThenBy(run => run.Reference).Take(limit)
            .Join(store.Engine.Set<RootBirthEntity>(), run => run.Reference, birth => birth.Reference, (run, birth) => new EndedRoot(run.Reference, run.SortAt, birth.Actor))
            .ToListAsync(token);
    }

    public async IAsyncEnumerable<IdleRoot> ReadIdleAsync(string tenant, IEnumerable<string> actors, [EnumeratorCancellation] CancellationToken token)
    {
        await foreach (var row in Idle(actors).AsNoTracking().AsAsyncEnumerable().WithCancellation(token))
            yield return ToIdleRoot(tenant, row);
    }

    public async Task<int> DeleteIdleAsync(string tenant, IReadOnlyDictionary<string, long> seen, CancellationToken token)
    {
        // A sender shares the workflow's row until it commits its message. Hold the rows first, so that the next query sees that message.
        var names = string.Join(", ", seen.Select((_, i) => $"{{{i}}}"));
        var held = await store.Dialect.HoldFree<StoredActor>(store.Engine, $"\"Id\" IN ({names})", nameof(StoredActor.Id), seen.Count, [.. seen.Keys])
            .Select(row => row.Id).ToListAsync(token);
        var idle = await Idle(held).Select(row => new { row.Id, row.Reference, row.Revision }).ToListAsync(token);
        var unchanged = idle.Where(row => row.Revision == seen[row.Id]).ToArray();
        if (unchanged.Length != 0)
            await DeletionWriter.RetireAsync(store.Dialect, store.Engine, tenant, [.. unchanged.Select(row => row.Id)],
                [.. unchanged.Select(row => row.Reference!)], store.Now, token);
        return unchanged.Length;
    }

    /// <summary>The tenant's workflows that ended with <paramref name="status"/> until <paramref name="until"/>. The list sorts them by their end.</summary>
    private IQueryable<ActorListItemEntity> Ended(string tenant, InstanceStatus status, long until) =>
        store.Engine.Set<ActorListItemEntity>().Where(run => run.Tenant == tenant && run.Status == (int)status && run.SortAt <= until &&
            run.EndedAt != null && run.ParkAt == null);

    private IQueryable<StoredActor> Idle(IEnumerable<string> actors) => store.Engine.Set<StoredActor>().Where(run => actors.Contains(run.Id) && !run.Retired &&
        run.Jobs == null && run.Children == null && run.CustomHandles == null && (run.Parent == null || run.TerminalRevision == run.Revision) &&
        !store.Engine.Set<StoredWait>().Any(wait => wait.Actor == run.Id) &&
        !store.Engine.Set<StoredMessage>().Any(message => message.Partition == run.Partition && message.Target == run.Id && !message.Done));

    private static IdleRoot ToIdleRoot(string tenant, StoredActor row)
    {
        try
        {
            var run = EfStore.DecodeRoot(row);
            var header = new ActorHeader(new(row.Reference!), run.Model, tenant, (ActorStatus)run.Status, run.Fault, null, run.TerminalAt, run.TypeData, run.Labels);
            return new(row.Id, row.Revision, (header, run.State ?? "null"));
        }
        // Whatever is wrong with the row, it says no more than that nobody can read it.
        catch (Exception)
        {
            return new(row.Id, row.Revision, Content: null);
        }
    }
}
