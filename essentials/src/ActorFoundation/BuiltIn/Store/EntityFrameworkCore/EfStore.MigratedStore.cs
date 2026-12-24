using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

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
    internal static async Task PrepareMigratedStoreAsync(KernelDb db, int partitions, CancellationToken token)
    {
        if (!db.UsesMigrations) throw new NotSupportedException("This store format does not come from the EF migrations.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partitions);
        await db.Database.OpenConnectionAsync(token);
        try
        {
            // One host prepares at a time: SQLite takes its write lock here, PostgreSQL a lock that ends with the transaction.
            await using var transaction = db.Database.GetDbConnection() is SqliteConnection sqlite
                ? sqlite.BeginTransaction(deferred: false)
                : await db.Database.GetDbConnection().BeginTransactionAsync(token);
            await using var enlistment = await db.Database.UseTransactionAsync(transaction, token);
            if (db.Database.IsSqlite()) await RequireSqliteInstallConnectionAsync(db, token);
            else await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(48602345, 1)", token);

            await RequireInstalledStoreVersionsAsync(db, FormatLock.None, token);
            if (db.Database.IsNpgsql()) await RequirePostgresWorkerPickupIndexesAsync(db, token);
            if (db.Database.IsSqlite()) await RequireSqliteWorkerPickupIndexesAsync(db, token);
            var create = !await db.Partitions.AnyAsync(token);
            if (create)
            {
                db.Partitions.AddRange(Enumerable.Range(0, partitions).Select(id => new PartitionEntity { Id = id }));
                if (db.Database.IsNpgsql())
                    db.Projections.AddRange(Enumerable.Range(0, partitions).Select(id => new ProjectionEntity { Partition = id }));
                await db.SaveChangesAsync(token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "FoundationRootIssuer" ("Singleton", "Key", "Partitions")
                    VALUES (true, {RandomNumberGenerator.GetBytes(32)}, {partitions})
                    """, token);
            }
            if (db.Database.IsSqlite()) await RequireSqliteFoundationShapeAsync(db, partitions, create, token);
            else
            {
                await RootPublicEventHost.InstallAsync(db, db.PublicEventHost, create, token);
                await RootAuthoredStandaloneEvents.InstallAsync(db, create, token);
                await PostgresRootAdmission.ReadInstalledPartitionCountAsync(db, token);
            }
            await transaction.CommitAsync(token);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
