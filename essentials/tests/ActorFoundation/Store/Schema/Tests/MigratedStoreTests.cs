using System.Data.Common;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.Hosting;
using Elsa.Persistence.EntityFramework;
using Kernel.EntityFramework;
using Kernel.Foundation.Contracts;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>The EF migrations create the engine's store, and the engine opens it (ADR 0102 section 2).</summary>
public sealed class MigratedStoreTests : IDisposable
{
    private const string ActorType = "workflow";
    private static readonly BoundScope Tenant = EmbeddedTenant.Bind("schema");
    private static readonly EfMigrateOptions Validate = new() { Policy = EfMigratePolicy.Validate };
    private static readonly EfMigrateOptions AutoMigrate = new() { Policy = EfMigratePolicy.AutoMigrate };
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("elsa-schema-");

    public void Dispose() => folder.Delete(recursive: true);

    [Fact]
    public async Task Sqlite_creates_a_store_the_engine_opens_and_orders_text_by_its_bytes()
    {
        var path = Path.Combine(folder.FullName, "engine.db");
        await PrepareSqliteAsync(path, AutoMigrate);
        // The second start finds nothing to apply, so a host that only validates may run it.
        await PrepareSqliteAsync(path, Validate);

        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Mode=ReadOnly");
        await connection.OpenAsync();
        // One marker row. The migrations version the tables, so there is no second stamp for them.
        Assert.Equal(["1"], await RowsAsync(connection, "SELECT CAST(\"Id\" AS TEXT) FROM \"KernelStoreVersions\" WHERE \"Id\" IN (1, 2)"));
        var tables = await RowsAsync(connection, "SELECT sql FROM sqlite_schema WHERE type = 'table' AND sql IS NOT NULL");
        Assert.DoesNotContain(tables, sql => sql.Contains("COLLATE NOCASE", StringComparison.OrdinalIgnoreCase) || sql.Contains("COLLATE RTRIM", StringComparison.OrdinalIgnoreCase));
        // Two queries name the index to use.
        var indexes = await RowsAsync(connection, "SELECT name FROM sqlite_schema WHERE type = 'index'");
        Assert.Contains("IX_FoundationRootInbox_CohortGroups", indexes);
        Assert.Contains("IX_FoundationRootInbox_CohortSequence", indexes);
    }

    [Fact]
    public async Task Sqlite_refuses_to_start_on_pending_migrations_and_creates_nothing()
    {
        var path = Path.Combine(folder.FullName, "pending.db");

        var refused = await Assert.ThrowsAsync<EfPendingMigrationsException>(() => PrepareSqliteAsync(path, Validate));

        Assert.Contains(ActorFoundationEfModule.ModuleName, refused.Message, StringComparison.Ordinal);
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False;Mode=ReadOnly");
        await connection.OpenAsync();
        Assert.Empty(await RowsAsync(connection, "SELECT name FROM sqlite_schema WHERE name NOT LIKE '\\_\\_%' ESCAPE '\\' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\'"));
    }

    [Fact]
    public async Task Sqlite_refuses_a_store_that_an_earlier_preview_created()
    {
        var path = Path.Combine(folder.FullName, "preview.db");
        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var create = connection.CreateCommand();
            create.CommandText = "CREATE TABLE \"KernelStoreVersions\" (\"Id\" INTEGER PRIMARY KEY)";
            await create.ExecuteNonQueryAsync();
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareSqliteAsync(path, AutoMigrate));

        Assert.Contains("earlier Elsa preview", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sqlite_refuses_a_store_from_an_unrelated_migration_history(bool validate)
    {
        var path = Path.Combine(folder.FullName, "previous.db");
        await PrepareSqliteAsync(path, AutoMigrate);
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        var table = ActorFoundationEfModule.HistoryTableName;
        await using (var change = connection.CreateCommand())
        {
            change.CommandText = $"""UPDATE "{table}" SET "MigrationId" = '20000101000000_PreviousInitial' """;
            Assert.Equal(1, await change.ExecuteNonQueryAsync());
        }

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => PrepareSqliteAsync(path, validate ? Validate : AutoMigrate));

        Assert.Contains("Use a new database", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["20000101000000_PreviousInitial"], await RowsAsync(connection, $"""SELECT "MigrationId" FROM "{table}" """));
    }

    [Fact]
    public async Task Sqlite_refuses_an_isolated_publisher_scope_before_it_opens_the_file()
    {
        var path = Path.Combine(folder.FullName, "isolated.db");

        await Assert.ThrowsAsync<ArgumentException>("publisherScope", () => SqliteEmbeddedHosting.PrepareStoreAsync(path, ActorType,
            protectsStarts: true, EmbeddedTenant.Isolate(Tenant, "test-run"), (_, _) => Task.CompletedTask));

        Assert.False(File.Exists(path));
    }

    [SkippableFact]
    public async Task PostgreSql_lets_several_hosts_start_on_an_empty_database_at_once()
    {
        await using var container = await StartAsync();

        await Task.WhenAll(Enumerable.Range(0, 6).Select(host => Task.Run(async () =>
        {
            // Spread out, so that some hosts look while another one is creating the tables.
            await Task.Delay(host * 100);
            await ActorFoundationMigrations.ApplyPostgreSqlAsync(container.GetConnectionString(), AutoMigrate);
        })));

        await ActorFoundationMigrations.ApplyPostgreSqlAsync(container.GetConnectionString(), Validate);
    }

    [SkippableFact]
    public async Task PostgreSql_creates_a_store_the_engine_opens_and_refuses_pending_migrations()
    {
        await using var container = await StartAsync();
        await container.ExecScriptAsync("CREATE TABLE someone_elses_orders (id integer PRIMARY KEY);");
        var connectionString = container.GetConnectionString();
        var options = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connectionString).Options;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        const string engineTables = "SELECT tablename FROM pg_tables WHERE schemaname = 'public' AND tablename NOT LIKE '\\_\\_%' AND tablename <> 'someone_elses_orders'";

        await Assert.ThrowsAsync<EfPendingMigrationsException>(() => ActorFoundationMigrations.ApplyPostgreSqlAsync(connectionString, Validate));
        Assert.Empty(await RowsAsync(connection, engineTables));

        foreach (var policy in new[] { AutoMigrate, Validate })
        {
            await ActorFoundationMigrations.ApplyPostgreSqlAsync(connectionString, policy);
            await PostgresPreviewHosting.PrepareStoreAsync(options, ActorType, protectsStarts: true, Tenant, default);
        }

        await using var schema = Schema();
        Assert.Equal(schema.Model.GetEntityTypes().Select(entity => entity.GetTableName()!).Where(name => !name.StartsWith("__", StringComparison.Ordinal))
            .Distinct().Order(StringComparer.Ordinal), (await RowsAsync(connection, engineTables)).Order(StringComparer.Ordinal));
        // The engine compares and pages text by its bytes, whatever the language of the database is.
        Assert.Empty(await RowsAsync(connection, """
            SELECT c.relname || '.' || a.attname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_collation l ON l.oid = a.attcollation
            WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND l.collname <> 'C' AND c.relname NOT LIKE '\_\_%'
            """));
    }

    /// <summary>The engine's own context maps some of the tables. The migrations must create what it expects.</summary>
    [Fact]
    public async Task The_engine_maps_only_columns_that_the_migrations_create()
    {
        await using var engine = PostgresPreviewHosting.CreateShippedContext(
            new DbContextOptionsBuilder<KernelDb>().UseNpgsql("Host=localhost;Database=elsa").Options, ActorType, protectsStarts: true, Tenant);
        await using var schema = Schema();
        var created = Columns(schema).ToHashSet(StringComparer.Ordinal);
        var mapped = Columns(engine).ToArray();

        Assert.NotEmpty(mapped);
        Assert.Empty(mapped.Where(column => !created.Contains(column)));
    }

    private static IEnumerable<string> Columns(DbContext context) =>
        from table in context.GetService<IDesignTimeModel>().Model.GetRelationalModel().Tables
        from column in table.Columns
        // A bigserial column is a bigint that the database numbers.
        select $"{table.Name}.{column.Name} {column.StoreType.Replace("bigserial", "bigint")}{(column.IsNullable ? "" : " not null")}";

    private static ActorFoundationPostgreSqlDbContext Schema() =>
        new(new DbContextOptionsBuilder<ActorFoundationPostgreSqlDbContext>().UseNpgsql("Host=localhost;Database=elsa").Options);

    private static Task PrepareSqliteAsync(string path, EfMigrateOptions options) => SqliteEmbeddedHosting.PrepareStoreAsync(path, ActorType,
        protectsStarts: true, Tenant, (connection, token) => ActorFoundationMigrations.ApplySqliteAsync(connection, options, token));

    private static async Task<IReadOnlyList<string>> RowsAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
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
