using System.Security.Cryptography;
using Elsa.Actors.Partitions;
using Microsoft.EntityFrameworkCore;
using ReferenceIssuerEntity = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.ReferenceIssuerEntity;
using StoredPartition = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.PartitionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>The key that signs actor references and the partitions those references address.</summary>
internal static class StoreIssuer
{
    /// <summary>Creates the partitions and issuer once, under the installer's marker lock and transaction.</summary>
    internal static async Task<bool> InstallIfEmptyAsync(ActorDb db, DbContext engine, int partitions, CancellationToken token)
    {
        if (await db.Partitions.AnyAsync(token)) return false;

        db.Partitions.AddRange(Enumerable.Range(0, partitions).Select(id => new PartitionEntity { Id = id }));
        await db.SaveChangesAsync(token);
        engine.Add(new ReferenceIssuerEntity { Singleton = true, Key = RandomNumberGenerator.GetBytes(32), PartitionCount = partitions });
        await engine.SaveChangesAsync(token);
        return true;
    }

    /// <summary>
    /// Refuses a store whose partitions are not the numbers from 0 to <paramref name="count"/>, with whole groups behind them
    /// (<see cref="PartitionGroups"/>) where the database can have them.
    /// </summary>
    internal static async Task RequirePartitionsAsync(EngineDialect dialect, DbContext engine, int count, CancellationToken token)
    {
        var installed = await engine.Set<StoredPartition>().Select(partition => partition.Id).Order().ToListAsync(token);
        var (groups, rest) = Math.DivRem(installed.Count - count, PartitionGroups.Size);
        if (count == 0 || groups < 0 || rest != 0 || groups > (dialect.HasPartitionGroups ? PartitionGroups.RoomBehind(count) : 0) ||
            !installed.SequenceEqual(Enumerable.Range(0, installed.Count)))
            throw new StoreFormatException("The store does not have the partitions that it was installed with.");
    }

    internal static async Task<ActorIssuer> ReadAsync(ActorDb db, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await FindAsync(engine, token) ?? throw Missing();
    }

    internal static Task<ActorIssuer?> FindAsync(DbContext engine, CancellationToken token) =>
        engine.Set<ReferenceIssuerEntity>().Select(issuer => new ActorIssuer(issuer.Key, issuer.PartitionCount)).SingleOrDefaultAsync(token);

    internal static StoreFormatException Missing() => new("The store has no issuer of references.");
}
