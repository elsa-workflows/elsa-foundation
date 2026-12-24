using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Kernel.Native.Run;

/// <summary>Creates a store the way a host does: the EF migrations first, then the rows only a host knows.</summary>
internal static class ProductStore
{
    private static readonly EfMigrateOptions Migrate = new() { Policy = EfMigratePolicy.AutoMigrate };

    internal static async Task PrepareAsync(KernelDb db, CancellationToken token, int partitions = 1)
    {
        var connection = db.Database.GetConnectionString() ?? throw new InvalidOperationException("The store has no connection string.");
        if (db.Database.IsNpgsql()) await ActorFoundationMigrations.ApplyPostgreSqlAsync(connection, Migrate, token);
        else await MigrateSqliteAsync(connection, token);
        await EfStore.PrepareMigratedStoreAsync(db, partitions, token);
    }

    /// <summary>The PostgreSQL store a host opens.</summary>
    internal static KernelDb Open(DbContextOptions<KernelDb> options, string actorType, bool protectsStarts) =>
        PostgresPreviewHosting.CreateFailedDeliveryRecoveryContext(options, actorType, protectsStarts, publisherScope: null);

    internal static async Task PrepareAsync(Func<KernelDb> open, CancellationToken token, int partitions = 1)
    {
        await using var db = open();
        await PrepareAsync(db, token, partitions);
    }

    internal static Task MigrateSqliteAsync(string connection, CancellationToken token) =>
        ActorFoundationMigrations.ApplySqliteAsync(connection, Migrate, token);
}
