using Elsa.Primitives.Exceptions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredPartition = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    /// <summary>Whether a child that a workflow was about to start was deleted, or can never start any more.</summary>
    internal static async ValueTask<FoundationChildBirthProof> ConfirmRootChildBirthAsync(Func<EngineDb> create, Contract.BoundScope scope,
        ActorCore.ActorRef child, string issuance, CancellationToken token)
    {
        try
        {
            await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
            var engine = snapshot.Engine;
            var key = await engine.Set<ReferenceIssuerEntity>().Select(issuer => issuer.Key).SingleAsync(token);
            if (FoundationChildIssuance.Verify(key, scope.Tenant, child, issuance) is not { } birth) return FoundationChildBirthProof.Unresolved;
            // The commit that starts the child can't land once the partition has a new owner or the parent has moved on. A child that is absent
            // from the same snapshot stays absent.
            var parent = FoundationRootCreator.ReferenceFor(key, scope.Tenant, new(birth.Parent, 1));
            var fenced = await IsIssuanceFencedAsync(engine, birth, parent, token);
            var births = engine.Set<RootBirthEntity>().Where(row => row.Reference == child.Id);
            if (await births.AnyAsync(row => row.Tenant == scope.Tenant && row.Actor == birth.Child && row.Fingerprint == birth.ChildFingerprint &&
                    engine.Set<StoredActor>().Any(actor => actor.Id == row.Actor && actor.Partition == row.Partition && actor.Retired), token))
                return FoundationChildBirthProof.BirthRetired;
            return fenced && !await births.AnyAsync(token) ? FoundationChildBirthProof.IssuanceFencedAbsent : FoundationChildBirthProof.Unresolved;
        }
        catch (Exception error) when (!token.IsCancellationRequested && DatabaseFailures.IsTemporary(error))
        {
            return FoundationChildBirthProof.Unresolved;
        }
    }

    // A missing parent says nothing, because the first turn of a workflow pins its children before its own rows exist.
    private static async Task<bool> IsIssuanceFencedAsync(EngineDbContext engine, FoundationChildIssuance birth, string parent, CancellationToken token)
    {
        var (partition, epoch) = birth.Fence();
        return await engine.Set<StoredPartition>().AnyAsync(row => row.Id == partition && row.Epoch > epoch, token) ||
            await engine.Set<StoredActor>().AnyAsync(actor => actor.Id == birth.Parent && actor.Partition == partition && actor.Revision >= birth.ParentRevision &&
                engine.Set<RootBirthEntity>().Any(row => row.Reference == parent && row.Actor == actor.Id && row.Fingerprint == birth.ParentFingerprint), token);
    }
}
