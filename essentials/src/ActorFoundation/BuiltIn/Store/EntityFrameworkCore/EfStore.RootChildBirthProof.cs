using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredPartition = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    /// <summary>Whether a child that a workflow was about to start was deleted, or can never start any more.</summary>
    internal static async ValueTask<FoundationChildBirthProof> ConfirmRootChildBirthAsync(Func<KernelDb> create, Contract.BoundScope scope,
        Contract.ActorRef child, string issuance, CancellationToken token)
    {
        await using var db = create();
        var dialect = EngineDialect.For(db);
        try
        {
            await using var transaction = await dialect.BeginAsync(db, writes: false, token);
            await using var engine = dialect.Open(db);
            var key = await engine.Set<ReferenceIssuerEntity>().Select(issuer => issuer.Key).SingleAsync(token);
            if (FoundationChildIssuance.Verify(key, scope.Tenant, child, issuance) is not { } birth) return FoundationChildBirthProof.Unresolved;
            // The commit that starts the child can't land once the partition has a new owner or the parent has moved on. That is read first,
            // so that a child that is absent after it stays absent.
            var parent = FoundationRootCreator.ReferenceFor(key, scope.Tenant, new(birth.Parent, 1));
            var fenced = await IsIssuanceFencedAsync(engine, birth, parent, token);
            var births = engine.Set<RootBirthEntity>().Where(row => row.Reference == child.Id);
            if (await births.AnyAsync(row => row.Tenant == scope.Tenant && row.Actor == birth.Child && row.Fingerprint == birth.ChildFingerprint &&
                    engine.Set<StoredActor>().Any(actor => actor.Id == row.Actor && actor.Partition == row.Partition && actor.Retired), token))
                return FoundationChildBirthProof.BirthRetired;
            return fenced && !await births.AnyAsync(token) ? FoundationChildBirthProof.IssuanceFencedAbsent : FoundationChildBirthProof.Unresolved;
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            // EF wraps a failure that Npgsql calls temporary.
            (error is InvalidOperationException { InnerException: { } cause } ? cause : error) is TimeoutException or SqliteException { SqliteErrorCode: 5 or 6 } or NpgsqlException { IsTransient: true })
        {
            return FoundationChildBirthProof.Unresolved;
        }
    }

    // A missing parent says nothing, because the first turn of a workflow pins its children before its own rows exist.
    private static async Task<bool> IsIssuanceFencedAsync(ActorFoundationDbContext engine, FoundationChildIssuance birth, string parent, CancellationToken token)
    {
        var (partition, epoch) = birth.Fence();
        return await engine.Set<StoredPartition>().AnyAsync(row => row.Id == partition && row.Epoch > epoch, token) ||
            await engine.Set<StoredActor>().AnyAsync(actor => actor.Id == birth.Parent && actor.Partition == partition && actor.Revision >= birth.ParentRevision &&
                engine.Set<RootBirthEntity>().Any(row => row.Reference == parent && row.Actor == actor.Id && row.Fingerprint == birth.ParentFingerprint), token);
    }
}
