using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class RuntimeModelMigrationPostgreSqlSmokeTests(RuntimeBookmarksPostgreSqlFixture fixture)
{
    [SkippableFact]
    public Task PostgreSql_model_migrations_install() =>
        RuntimeModelMigrationProviderSmoke.RunAsync(fixture,
            connection => new RuntimePostgreSqlDbContext(new DbContextOptionsBuilder<RuntimePostgreSqlDbContext>()
                .UseNpgsql(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options));
}

[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class RuntimeModelMigrationSqlServerSmokeTests(RuntimeBookmarksSqlServerFixture fixture)
{
    [SkippableFact]
    public Task SqlServer_model_migrations_install() =>
        RuntimeModelMigrationProviderSmoke.RunAsync(fixture,
            connection => new RuntimeSqlServerDbContext(new DbContextOptionsBuilder<RuntimeSqlServerDbContext>()
                .UseSqlServer(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options));
}

[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class RuntimeModelMigrationMySqlSmokeTests(RuntimeBookmarksMySqlFixture fixture)
{
    [SkippableFact]
    public Task MySql_model_migrations_install() =>
        RuntimeModelMigrationProviderSmoke.RunAsync(fixture,
            connection => new RuntimeMySqlDbContext(new DbContextOptionsBuilder<RuntimeMySqlDbContext>()
                .UseMySQL(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options));
}

internal static class RuntimeModelMigrationProviderSmoke
{
    public static async Task RunAsync(RuntimeBookmarksProviderFixture fixture, Func<string, RuntimeDbContext> open)
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "The native provider is unavailable.");
        // The fixture may already serve other contracts. Each migration case owns a distinct database.
        var connection = new DbConnectionStringBuilder { ConnectionString = fixture.ConnectionString };
        foreach (var key in connection.Keys.Cast<string>().Where(key => key.Equals("Database", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("Initial Catalog", StringComparison.OrdinalIgnoreCase)).ToArray()) connection.Remove(key);
        connection["Database"] = "elsa_model_migration_" + Guid.NewGuid().ToString("N");
        var selected = connection.ConnectionString;
        try
        {
            await using (var context = open(selected))
            {
                Assert.False(context.Database.HasPendingModelChanges());
                var migrations = context.Database.GetMigrations().ToArray();
                await context.Database.MigrateAsync();
                Assert.Equal(migrations, await context.Database.GetAppliedMigrationsAsync());
                Assert.Empty(await context.Database.GetPendingMigrationsAsync());
                Assert.Empty(await context.Set<Entities.RuntimeModelExecutionEntity>().ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeModelInputEntity>().ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryHeadEntity>().Take(1).ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryEventEntity>().Take(1).ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryBookmarkEntity>().Take(1).ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryBookmarkCountEntity>().Take(1).ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryActivityEntity>().Take(1).ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryOccurrenceEntity>().Take(1).ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryOccurrenceMembershipEntity>().Take(1).ToArrayAsync());
                Assert.Empty(await context.Set<Entities.RuntimeHistoryOccurrenceCounterEntity>().Take(1).ToArrayAsync());
            }
        }
        finally
        {
            await using var cleanup = open(selected);
            await cleanup.Database.EnsureDeletedAsync();
        }
    }
}
