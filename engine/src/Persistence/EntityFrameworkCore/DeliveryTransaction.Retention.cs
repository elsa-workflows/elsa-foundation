using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    // Two first changes of a tenant find no row to wait for.
    public Task LockRetentionPolicyAsync(string tenant, CancellationToken token) =>
        store.LockRetentionPolicyAsync(["retention-policy:" + tenant], token);

    public Task<StoredRetentionPolicy?> FindRetentionPolicyAsync(string tenant, bool hold, CancellationToken token) =>
        store.FindRetentionPolicyAsync(tenant, hold, token);

    public Task WriteRetentionPolicyAsync(string tenant, StoredRetentionPolicy next, CancellationToken token) =>
        store.WriteRetentionPolicyAsync(tenant, next, token);

    public Task<long> CountEndedAsync(string tenant, string actorType, InstanceStatus status, long? after, long until, CancellationToken token) =>
        store.CountEndedAsync(tenant, actorType, status, after, until, token);

    public Task<IReadOnlyList<EndedRoot>> ReadEndedAsync(string tenant, InstanceStatus status, long until, ActorRetentionCursor? from, int limit,
        CancellationToken token) => store.ReadEndedAsync(tenant, status, until, from, limit, token);

    public IAsyncEnumerable<IdleRoot> ReadIdleAsync(string tenant, IEnumerable<string> actors, CancellationToken token) =>
        store.ReadIdleAsync(tenant, actors, token);

    public Task<int> DeleteIdleAsync(string tenant, IReadOnlyDictionary<string, long> seen, CancellationToken token) =>
        store.DeleteIdleAsync(tenant, seen, token);
}
