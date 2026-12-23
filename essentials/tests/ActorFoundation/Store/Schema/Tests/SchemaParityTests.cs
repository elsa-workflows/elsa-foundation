using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.Hosting;
using Elsa.Persistence.EntityFramework;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>
/// The engine still installs its own tables. Until it uses the migrations, both routes must create the same schema.
/// A change to the installer's tables fails here until the EF model has it too, with a new migration.
/// Triggers are not compared: ADR 0102 removes them. SQLite's checks are not either, because it cannot list them:
/// the migrations leave out a few that only SQLite's installer has.
/// </summary>
public sealed class SchemaParityTests
{
    private static readonly BoundScope Tenant = EmbeddedTenant.Bind("schema");

    [Fact]
    public async Task Sqlite_migrations_create_the_tables_the_engine_installs()
    {
        var folder = Directory.CreateTempSubdirectory("elsa-schema-");
        try
        {
            var installed = Path.Combine(folder.FullName, "installed.db");
            await SqliteEmbeddedFoundation.WithFailedDeliveryRecovery(installed, "node", "workflow", (_, _) => new(true), Tenant).InstallShippedAsync(default);
            var migrated = $"Data Source={Path.Combine(folder.FullName, "migrated.db")};Pooling=False";
            await MigrateAsync(new ActorFoundationSqliteDbContext(Options<ActorFoundationSqliteDbContext>(EfProviderNames.Sqlite, migrated)));

            await using var one = new SqliteConnection($"Data Source={installed};Pooling=False;Mode=ReadOnly");
            await using var other = new SqliteConnection(migrated);
            await one.OpenAsync();
            await other.OpenAsync();
            AssertSame(await SchemaDescription.OfSqliteAsync(one), await SchemaDescription.OfSqliteAsync(other),
                // Tables that only the triggers use.
                onlyInstalled: ["FoundationRootOutcomeCommit", "FoundationRootPendingOutcomes"],
                // Written on PostgreSQL only. Both databases get the same tables.
                onlyMigrated: ["column Messages.FoundationSelfContent BLOB"]);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [SkippableFact]
    public async Task PostgreSql_migrations_create_the_tables_the_engine_installs()
    {
        await using var container = await StartAsync();
        await container.ExecScriptAsync("CREATE DATABASE migrated;");
        var installed = container.GetConnectionString();
        var migrated = new NpgsqlConnectionStringBuilder(installed) { Database = "migrated" }.ConnectionString;
        await PostgresPreviewHosting.InstallFailedDeliveryRecoveryAsync(new DbContextOptionsBuilder<KernelDb>().UseNpgsql(installed).Options,
            "workflow", protectsStarts: true, Tenant, sharedDatabase: false, default);
        await MigrateAsync(new ActorFoundationPostgreSqlDbContext(Options<ActorFoundationPostgreSqlDbContext>(EfProviderNames.PostgreSql, migrated)));

        await using var one = new NpgsqlConnection(installed);
        await using var other = new NpgsqlConnection(migrated);
        await one.OpenAsync();
        await other.OpenAsync();
        const string deferred = " DEFERRABLE INITIALLY DEFERRED";
        var expected = await SchemaDescription.OfPostgreSqlAsync(one);
        // EF has no foreign key that waits for the commit. ADR 0102 names the two writes to reorder before these tables are used.
        Assert.Equal(4, expected.Count(line => line.EndsWith(deferred, StringComparison.Ordinal)));
        AssertSame(expected.Select(line => line.Replace(deferred, "", StringComparison.Ordinal)
                    .Replace("CHECK \"Singleton\" = true", "CHECK \"Singleton\"", StringComparison.Ordinal)).ToHashSet(),
            await SchemaDescription.OfPostgreSqlAsync(other),
            // The version of one group of tables. Migrations record versions.
            onlyInstalled: ["FoundationWorkflowHistoryFormat"],
            onlyMigrated: []);
        Assert.Empty(await SchemaDescription.LanguageOrderedAsync(other));
    }

    /// <summary>Compares two schemas, apart from the named tables or whole lines.</summary>
    private static void AssertSame(IEnumerable<string> installed, IEnumerable<string> migrated, string[] onlyInstalled, string[] onlyMigrated)
    {
        var left = installed.Where(line => !onlyInstalled.Any(table => line.Split(' ', 3)[1].Split('.')[0] == table)).ToHashSet();
        // Every EF module keeps its migration history and version records beside its own tables.
        var right = migrated.Where(line => !line.Split(' ', 3)[1].StartsWith("__", StringComparison.Ordinal) && !onlyMigrated.Contains(line)).ToHashSet();
        Assert.True(left.Count(line => line.StartsWith("table ", StringComparison.Ordinal)) == 52, "The engine has 52 tables. Was one added or removed?");
        var missing = left.Except(right).Order(StringComparer.Ordinal).Select(line => "only installed: " + line);
        var extra = right.Except(left).Order(StringComparer.Ordinal).Select(line => "only migrated:  " + line);
        var differences = missing.Concat(extra).ToArray();
        Assert.True(differences.Length == 0, string.Join(Environment.NewLine, differences));
    }

    private static DbContextOptions<TContext> Options<TContext>(string provider, string connection) where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.Use(builder, provider, connection, ActorFoundationEfModule.HistoryTableName, typeof(TContext).Assembly.GetName().Name, null);
        return builder.Options;
    }

    private static async Task MigrateAsync(DbContext context)
    {
        await using (context) await context.Database.MigrateAsync();
    }

    private static async Task<PostgreSqlContainer> StartAsync()
    {
        try
        {
            var container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await container.StartAsync();
            return container;
        }
        catch (Exception exception) when (Environment.GetEnvironmentVariable("ELSA_ACTOR_FOUNDATION_REQUIRE_POSTGRES") is not ("1" or "true"))
        {
            throw new SkipException($"PostgreSQL unavailable: {exception.Message}");
        }
    }
}
