using System.Security.Cryptography;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using ReferenceIssuerEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.ReferenceIssuerEntity;
using StoredPartition = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>The key that signs actor references and the partitions those references address.</summary>
internal static class StoreIssuer
{
    /// <summary>Creates the partitions and issuer once, under the installer's marker lock and transaction.</summary>
    internal static async Task<bool> InstallIfEmptyAsync(EngineDb db, EngineDbContext engine, int partitions, CancellationToken token)
    {
        if (await db.Partitions.AnyAsync(token)) return false;

        db.Partitions.AddRange(Enumerable.Range(0, partitions).Select(id => new PartitionEntity { Id = id }));
        await db.SaveChangesAsync(token);
        engine.Add(new ReferenceIssuerEntity { Singleton = true, Key = RandomNumberGenerator.GetBytes(32), PartitionCount = partitions });
        await engine.SaveChangesAsync(token);
        return true;
    }

    /// <summary>Refuses a store whose partitions are not the numbers from 0 to <paramref name="count"/>.</summary>
    internal static async Task RequirePartitionsAsync(EngineDbContext engine, int count, CancellationToken token)
    {
        var installed = await engine.Set<StoredPartition>().Select(partition => partition.Id).Order().ToListAsync(token);
        if (count == 0 || !installed.SequenceEqual(Enumerable.Range(0, count)))
            throw new StoreFormatException("The store does not have the partitions that it was installed with.");
    }

    internal static async Task<RootIssuer> ReadAsync(EngineDb db, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await FindAsync(engine, token) ?? throw Missing();
    }

    internal static Task<RootIssuer?> FindAsync(EngineDbContext engine, CancellationToken token) =>
        engine.Set<ReferenceIssuerEntity>().Select(issuer => new RootIssuer(issuer.Key, issuer.PartitionCount)).SingleOrDefaultAsync(token);

    internal static StoreFormatException Missing() => new("The store has no issuer of references.");
}
