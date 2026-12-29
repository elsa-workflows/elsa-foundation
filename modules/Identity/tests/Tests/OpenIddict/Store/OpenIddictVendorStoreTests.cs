using Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.HostMigration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using Xunit;
using static Elsa.Foundation.Identity.Tests.OpenIddict.Store.OpenIddictStoreTestHost;

namespace Elsa.Foundation.Identity.Tests.OpenIddict.Store;

/// <summary>Proves the host-owned OpenIddict vendor choice remains executable after removing Elsa's wrapper.</summary>
public sealed class OpenIddictVendorStoreTests
{
    [Fact]
    public async Task Vendor_registration_creates_and_reads_an_openiddict_token()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CShells:Shells:default:Features:FoundationIdentityOpenIddict:IsDevelopmentOrDemo"] = "true"
            })
            .Build();
        await using var provider = CreateProvider(configuration);
        await StartAsync(provider);

        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>().Database;
        Assert.True(database.IsInMemory());
        Assert.True(await database.CanConnectAsync());

        var id = await CreateTokenAsync(scope.ServiceProvider, "store-user");

        Assert.False(string.IsNullOrWhiteSpace(id));
        var manager = scope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        Assert.NotNull(await manager.FindByIdAsync(id!));
    }

    [Fact]
    public async Task Vendor_registration_migrates_and_reopens_durable_sqlite_store()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-openiddict-store-");
        try
        {
            var databasePath = Path.Combine(directory.FullName, "tokens.db");
            await AssertDurableSqliteStoreAsync(DurableConfiguration(databasePath), databasePath);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Shared_elsa_resource_does_not_redirect_the_host_owned_openiddict_store()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-openiddict-store-resource-");
        try
        {
            var databasePath = Path.Combine(directory.FullName, "tokens.db");
            var configuration = new ConfigurationBuilder()
                .AddConfiguration(DurableConfiguration(databasePath))
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Elsa:Persistence:DefaultResource"] = "primary",
                    ["Elsa:Persistence:Resources:primary:Provider"] = "PostgreSql",
                    ["Elsa:Persistence:Resources:primary:ConnectionName"] = "Shared",
                    ["ConnectionStrings:Shared"] = "Host=resource-should-not-be-opened;Database=elsa;Username=elsa;Password=canary"
                })
                .Build();

            await AssertDurableSqliteStoreAsync(configuration, databasePath);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>An app that applies its migrations itself can do so in a host that only validates.</summary>
    [Fact]
    public async Task Under_Validate_the_app_can_still_migrate_the_store_itself()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-openiddict-store-app-");
        var databasePath = Path.Join(directory.FullName, "tokens.db");
        try
        {
            await using var provider = CreateProvider(DurableConfiguration(databasePath, EfMigratePolicy.Validate));

            await provider.GetRequiredService<IElsaStoreMigration>().MigrateAsync(CancellationToken.None);

            await StartAsync(provider);
        }
        finally
        {
            ClearStorePool(databasePath);
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A host that only validates leaves the store alone and refuses to start on a pending migration, with the command that applies
    /// it. That command migrates the store the host then starts on.
    /// </summary>
    [Fact]
    public async Task Under_Validate_the_host_starts_only_after_the_tool_has_migrated_the_store()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-openiddict-store-validate-");
        var databasePath = Path.Join(directory.FullName, "tokens.db");
        try
        {
            var configuration = DurableConfiguration(databasePath, EfMigratePolicy.Validate);
            await using (var provider = CreateProvider(configuration))
            {
                var refusal = await Assert.ThrowsAsync<EfPendingMigrationsException>(() => StartAsync(provider));
                Assert.Contains("--modules Identity.OpenIddict --provider Sqlite --connection-env", refusal.Message, StringComparison.Ordinal);
            }

            await ApplyWithToolAsync("Sqlite", ConnectionTo(databasePath));

            await using var started = CreateProvider(configuration);
            await StartAsync(started);
            await using var scope = started.CreateAsyncScope();
            await CreateTokenAsync(scope.ServiceProvider, "validated-user");
        }
        finally
        {
            ClearStorePool(databasePath);
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// A SQLite migration lock a killed process left behind fails the host's start with the way to clear it instead of hanging it,
    /// under the bound the host's configuration sets (#2196).
    /// </summary>
    [Fact]
    public async Task The_start_reports_a_stale_sqlite_lock_older_than_the_configured_bound()
    {
        var directory = Directory.CreateTempSubdirectory("elsa-openiddict-store-lock-");
        try
        {
            var databasePath = Path.Join(directory.FullName, "tokens.db");
            await using (var connection = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    "CREATE TABLE \"__EFMigrationsLock\" (\"Id\" INTEGER NOT NULL CONSTRAINT \"PK___EFMigrationsLock\" PRIMARY KEY, \"Timestamp\" TEXT NOT NULL);" +
                    $"INSERT INTO \"__EFMigrationsLock\"(\"Id\", \"Timestamp\") VALUES(1, '{DateTimeOffset.UtcNow.AddMinutes(-2):yyyy-MM-dd HH:mm:ss.fffffffzzz}');";
                await command.ExecuteNonQueryAsync();
            }

            var configuration = new ConfigurationBuilder()
                .AddConfiguration(DurableConfiguration(databasePath))
                .AddInMemoryCollection([new KeyValuePair<string, string?>(
                    $"{EfMigrateOptions.SectionName}:{nameof(EfMigrateOptions.SqliteMigrationLockStaleAfter)}", "00:01:00")])
                .Build();
            await using var provider = CreateProvider(configuration);

            var failure = await Assert.ThrowsAsync<EfMigrationLockStaleException>(() => StartAsync(provider).WaitAsync(TimeSpan.FromSeconds(60)));

            Assert.Contains("00:01:00", failure.Message, StringComparison.Ordinal);
        }
        finally
        {
            ClearStorePool(Path.Join(directory.FullName, "tokens.db"));
            directory.Delete(recursive: true);
        }
    }

    private static async Task AssertDurableSqliteStoreAsync(IConfiguration configuration, string databasePath)
    {
        string id;
        await using (var writer = CreateProvider(configuration))
        {
            await StartAsync(writer);
            await using var scope = writer.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>().Database;
            Assert.True(database.IsSqlite());
            Assert.Single(await database.GetAppliedMigrationsAsync());
            id = await CreateTokenAsync(scope.ServiceProvider, "durable-user");
        }

        Assert.True(File.Exists(databasePath));
        await using var reader = CreateProvider(configuration);
        await StartAsync(reader);
        await using var readScope = reader.CreateAsyncScope();
        var manager = readScope.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>();
        Assert.NotNull(await manager.FindByIdAsync(id));
    }
}
