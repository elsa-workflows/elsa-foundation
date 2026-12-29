using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using ReferenceIssuerEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.ReferenceIssuerEntity;
using StoredVersion = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.StoreVersionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The store whose tables the EF migrations create (ADR 0102 section 2). The migrations also write the version marker. What is left is
/// data only this host knows: how many partitions there are, a random key, and the actor type and publisher that the store belongs to.
/// </summary>
public sealed partial class EfStore
{
    /// <summary>
    /// Writes the starting rows of a new store, or checks that an existing store belongs to this host. It creates no database
    /// objects, so a host that validates its migrations needs no permission to.
    /// </summary>
    internal static async Task PrepareMigratedStoreAsync(EngineDb db, int partitions, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partitions);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(partitions, FoundationRootCreator.MaxPartitions);
        var dialect = EngineDialect.For(db);
        await using var transaction = await dialect.BeginAsync(db, readOnly: false, token);
        await dialect.RequireSafeConnectionAsync(db, token);
        await RequireStoreVersionsAsync(db, token);
        await using var engine = dialect.Open(db);
        // One host prepares at a time. The next one then has to see what the previous one wrote.
        await dialect.Hold<StoredVersion>(engine, "\"Id\" = {0}", StoreVersionEntity.MarkerId).AsNoTracking().SingleAsync(token);
        await RequireWorkerIndexesAsync(db, token);
        var create = !await db.Partitions.AnyAsync(token);
        if (create)
        {
            db.Partitions.AddRange(Enumerable.Range(0, partitions).Select(id => new PartitionEntity { Id = id }));
            await db.SaveChangesAsync(token);
            engine.Add(new ReferenceIssuerEntity { Singleton = true, Key = RandomNumberGenerator.GetBytes(32), PartitionCount = partitions });
            await engine.SaveChangesAsync(token);
        }
        await RootPublicEventHost.InstallAsync(db, db.PublicEventHost, create, token);
        await RootAuthoredStandaloneEvents.InstallAsync(db, create, token);
        await RootAdmission.RequirePartitionsAsync(engine, (await StoreIssuer.ReadAsync(db, token)).PartitionCount, token);
        await transaction.CommitAsync(token);
    }
}
