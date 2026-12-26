using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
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
        await db.Database.OpenConnectionAsync(token);
        try
        {
            // One host prepares at a time: SQLite takes its write lock here, and other databases hold the version of the store. The next host
            // then has to see what the previous one wrote, whatever the database's own isolation level is.
            await using var transaction = db.Database.GetDbConnection() is SqliteConnection sqlite
                ? sqlite.BeginTransaction(deferred: false)
                : await db.Database.GetDbConnection().BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            await using var enlistment = await db.Database.UseTransactionAsync(transaction, token);
            if (db.Database.IsSqlite()) await RequireSqliteInstallConnectionAsync(db, token);
            await RequireStoreVersionsAsync(db, token);
            await using var engine = EngineDialect.For(db).Open(db);
            await EngineDialect.For(db).Hold<StoredVersion>(engine, "\"Id\" = {0}", StoreVersionEntity.MarkerId).AsNoTracking().SingleAsync(token);
            await RequireWorkerIndexesAsync(db, token);
            var create = !await db.Partitions.AnyAsync(token);
            if (create)
            {
                db.Partitions.AddRange(Enumerable.Range(0, partitions).Select(id => new PartitionEntity { Id = id }));
                await db.SaveChangesAsync(token);
                engine.Add(new ReferenceIssuerEntity { Singleton = true, Key = RandomNumberGenerator.GetBytes(32), PartitionCount = partitions });
                await engine.SaveChangesAsync(token);
            }
            if (db.Database.IsSqlite()) await RequireSqliteFoundationShapeAsync(db, partitions, create, token);
            else
            {
                await RootPublicEventHost.InstallAsync(db, db.PublicEventHost, create, token);
                await RootAuthoredStandaloneEvents.InstallAsync(db, create, token);
                await RootAdmission.RequirePartitionsAsync(engine, (await StoreIssuer.ReadAsync(db, token)).PartitionCount, token);
            }
            await transaction.CommitAsync(token);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
