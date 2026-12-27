using Elsa.Workflows.Engine.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Elsa.Workflows.Engine.Actors;
using IActorType = Elsa.Actors.Core.IActorType;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    internal async Task<ActorRetentionPolicy> ReadRootRetentionPolicyAsync(BoundScope scope, string actorType, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        RequireRetainedType(actorType);
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return (await new RetentionPolicyStore(snapshot.Db, snapshot.Engine, scope.Tenant, actorType).ReadAsync(token)).Policy;
    }

    internal Task<ActorRetentionPolicyChange> TryApplyRootRetentionPolicyAsync(BoundScope scope, string actorType,
        long expectedRevision, ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        ArgumentOutOfRangeException.ThrowIfNegative(automaticNewlyEligibleLimit);
        RetentionPolicyStore.Require(proposed);
        RequireRetainedType(actorType);
        return StoreTransaction.RunAsync(create, async (store, ct) =>
        {
            var change = await new RetentionPolicyStore(store.Db, store.Engine, scope.Tenant, actorType)
                .TryApplyAsync(expectedRevision, proposed, automaticNewlyEligibleLimit, confirmation, ct);
            store.HasNoChanges = change.Outcome != ActorRetentionPolicyChangeOutcome.Applied;
            return change;
        }, token);
    }

    /// <summary>Deletes one page of the tenant's ended workflows whose window has passed, oldest first.</summary>
    internal Task<ActorRetentionPage> DeleteExpiredRootsAsync(BoundScope scope, string actorType, IActorType actor, int limit,
        ActorRetentionCursor? from, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        RequireRetainedType(actorType);
        return StoreTransaction.RunAsync(create, (store, ct) =>
            new RetentionSweep(store.Db, store.Engine, scope.Tenant, actorType, actor).DeletePageAsync(limit, from, ct), token);
    }

    private static void RequireRetainedType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType)) throw new ArgumentException("Invalid root retention actor type.", nameof(actorType));
    }
}
