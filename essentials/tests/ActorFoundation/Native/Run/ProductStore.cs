using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Kernel.EntityFramework;
using Kernel.Foundation.Sqlite;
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

    internal static async Task PrepareAsync(Func<KernelDb> open, CancellationToken token, int partitions = 1)
    {
        await using var db = open();
        if (db.UsesMigrations)
        {
            await PrepareAsync(db, token, partitions);
            return;
        }
        // A PostgreSQL qualification profile still brings its own installer.
        var store = new EfStore(open, postgres: true);
        await store.CreateAsync(partitions);
        await store.InstallPreviewRootSchemaAsync(token);
    }

    /// <summary>Records which schedule actor the store belongs to, as the first owner to start does.</summary>
    internal static async Task BindScheduleOwnerAsync(Func<KernelDb> open, string scheduleActorType, CancellationToken token)
    {
        await using var db = open();
        await RootScheduleOwnerMode.BindAsync(db, scheduleActorType, token);
    }

    /// <summary>Prepares the file this composition owns and binds the composition to it.</summary>
    internal static Task InstallAsync(this SqliteEmbeddedFoundation foundation, CancellationToken token) =>
        foundation.PrepareStoreAsync(MigrateSqliteAsync, token);

    internal static Task InstallSqliteAsync(string path, string actorType, bool protectsStarts, CancellationToken token) =>
        SqliteEmbeddedHosting.PrepareStoreAsync(path, actorType, protectsStarts, publisherScope: null, MigrateSqliteAsync, token);

    /// <summary>Installs a SQLite store: the product's through its migrations, a qualification profile's through its own installer.</summary>
    internal static Task InstallSqliteAsync(KernelDb db, int partitions, CancellationToken token) =>
        db.UsesMigrations ? PrepareAsync(db, token, partitions) : EfStore.InstallSqliteShippedAsync(db, partitions, token);

    internal static Task MigrateSqliteAsync(string connection, CancellationToken token) =>
        ActorFoundationMigrations.ApplySqliteAsync(connection, Migrate, token);
}
