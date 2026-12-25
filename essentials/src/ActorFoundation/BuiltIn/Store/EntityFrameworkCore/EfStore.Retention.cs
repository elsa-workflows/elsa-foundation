using Kernel.Durable;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Hosting;
using IActorType = Kernel.Foundation.Contracts.IActorType;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal async Task<ActorRetentionPolicy> ReadRootRetentionPolicyAsync(BoundScope scope, string actorType, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        RequireRetainedType(actorType);
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginReadAsync(db, token);
        await using var engine = dialect.Open(db);
        return (await new RetentionPolicyStore(db, engine, scope.Tenant, actorType).ReadAsync(token)).Policy;
    }

    internal async Task<ActorRetentionPolicyChange> TryApplyRootRetentionPolicyAsync(BoundScope scope, string actorType,
        long expectedRevision, ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(proposed);
        ArgumentOutOfRangeException.ThrowIfNegative(expectedRevision);
        ArgumentOutOfRangeException.ThrowIfNegative(automaticNewlyEligibleLimit);
        RetentionPolicyStore.Require(proposed);
        RequireRetainedType(actorType);
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginWriteAsync(db, token);
        await using var engine = dialect.Open(db);
        var change = await new RetentionPolicyStore(db, engine, scope.Tenant, actorType)
            .TryApplyAsync(expectedRevision, proposed, automaticNewlyEligibleLimit, confirmation, token);
        if (change.Outcome == ActorRetentionPolicyChangeOutcome.Applied) await transaction.CommitAsync(token);
        return change;
    }

    /// <summary>Deletes one page of the tenant's ended workflows whose window has passed, oldest first.</summary>
    internal async Task<ActorRetentionPage> DeleteExpiredRootsAsync(BoundScope scope, string actorType, IActorType actor, int limit,
        ActorRetentionCursor? from, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        RequireRetainedType(actorType);
        await using var db = create();
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginWriteAsync(db, token);
        await using var engine = dialect.Open(db);
        var page = await new RetentionSweep(db, engine, scope.Tenant, actorType, actor).DeletePageAsync(limit, from, token);
        await transaction.CommitAsync(token);
        return page;
    }

    private static void RequireRetainedType(string actorType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actorType);
        if (!FoundationMetadataLimits.FitsName(actorType)) throw new ArgumentException("Invalid root retention actor type.", nameof(actorType));
    }
}
