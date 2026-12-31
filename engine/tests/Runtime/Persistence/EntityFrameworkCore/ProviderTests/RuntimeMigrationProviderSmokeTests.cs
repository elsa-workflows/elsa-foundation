using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class RuntimeMigrationPostgreSqlSmokeTests(RuntimeBookmarksPostgreSqlFixture fixture)
{
    [SkippableFact]
    public Task PostgreSql_migrations_install_the_runtime_schema() =>
        RuntimeMigrationProviderSmoke.RunAsync(fixture, connection => new RuntimePostgreSqlDbContext(new DbContextOptionsBuilder<RuntimePostgreSqlDbContext>()
                .UseNpgsql(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options));
}

[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class RuntimeMigrationSqlServerSmokeTests(RuntimeBookmarksSqlServerFixture fixture)
{
    [SkippableFact]
    public Task SqlServer_migrations_install_the_runtime_schema() =>
        RuntimeMigrationProviderSmoke.RunAsync(fixture, connection => new RuntimeSqlServerDbContext(new DbContextOptionsBuilder<RuntimeSqlServerDbContext>()
                .UseSqlServer(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options));
}

[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class RuntimeMigrationMySqlSmokeTests(RuntimeBookmarksMySqlFixture fixture)
{
    [SkippableFact]
    public Task MySql_migrations_install_the_runtime_schema() =>
        RuntimeMigrationProviderSmoke.RunAsync(fixture, connection => new RuntimeMySqlDbContext(new DbContextOptionsBuilder<RuntimeMySqlDbContext>()
                .UseMySQL(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options));
}

internal static class RuntimeMigrationProviderSmoke
{
    public static async Task RunAsync(RuntimeBookmarksProviderFixture fixture, Func<string, RuntimeDbContext> open)
    {
        Skip.IfNot(fixture.IsAvailable, fixture.SkipReason ?? "The native provider is unavailable.");
        // The fixture may already serve other contracts, so this test owns a distinct database.
        var connection = new DbConnectionStringBuilder { ConnectionString = fixture.ConnectionString };
        connection.Remove("Initial Catalog");
        connection["Database"] = "elsa_migration_" + Guid.NewGuid().ToString("N");
        await using var context = open(connection.ConnectionString);
        try
        {
            Assert.False(context.Database.HasPendingModelChanges());
            await context.Database.MigrateAsync();
            Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());

            // The installed tables are exactly the ones the model maps.
            await context.Database.OpenConnectionAsync();
            var installed = context.Database.GetDbConnection().GetSchema("Tables").Rows.Cast<DataRow>()
                .Select(row => ((string)row["TABLE_NAME"]).ToLowerInvariant()).ToHashSet();
            installed.Remove(RuntimeEfModule.HistoryTableName.ToLowerInvariant());
            Assert.Equal(context.Model.GetEntityTypes().Select(type => type.GetTableName()!.ToLowerInvariant()).Order(StringComparer.Ordinal),
                installed.Order(StringComparer.Ordinal));
        }
        finally
        {
            await context.Database.EnsureDeletedAsync();
        }
    }
}
