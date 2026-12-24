using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text.Json;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFramework;
using Elsa.Persistence.EntityFramework.Tooling;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>
/// <c>dotnet elsa persistence</c> on the engine's store (#6906). The command migrates without the engine's own start, so it has to
/// refuse a store of another Elsa preview by itself, before it changes anything.
/// </summary>
public sealed class PersistenceCommandTests(PersistenceCommandTests.Servers servers) : IClassFixture<PersistenceCommandTests.Servers>
{
    private const string Module = ActorFoundationEfModule.ModuleName;
    private const string OtherInitial = "20000101000000_Initial";
    private static readonly string History = ActorFoundationEfModule.HistoryTableName;

    [SkippableTheory]
    [InlineData("Sqlite", true)]
    [InlineData("Sqlite", false)]
    [InlineData("PostgreSql", true)]
    [InlineData("PostgreSql", false)]
    public async Task Apply_refuses_a_store_of_another_preview_before_it_changes_anything(string provider, bool hasHistory)
    {
        var database = await servers.CreateAsync(provider);
        await CreateOtherPreviewAsync(database, hasHistory);
        var before = await database.DescribeAsync();
        using var commands = new CommandLog(database.Name);

        var (exitCode, response) = await RunAsync("apply", database);

        // Before the statements, so that a failure shows what the command said.
        var error = response.GetProperty("error");
        var message = error.GetProperty("message").GetString()!;
        Assert.Contains("Use a new database", message, StringComparison.Ordinal);
        Assert.Contains($"'{Module}'", message, StringComparison.Ordinal);
        Assert.Equal("module-apply-failed", error.GetProperty("code").GetString());
        Assert.Equal(EfToolingExitCode.DatabaseFailure, exitCode);
        // An unchanged store could also be a rollback. These are the statements that ran.
        Assert.NotEmpty(commands.Statements);
        Assert.Empty(commands.Changes);
        Assert.Equal(before, await database.DescribeAsync());
        if (database.Secret is { } secret) Assert.DoesNotContain(secret, response.GetRawText(), StringComparison.Ordinal);
    }

    [SkippableTheory]
    [InlineData("Sqlite", true)]
    [InlineData("Sqlite", false)]
    [InlineData("PostgreSql", true)]
    [InlineData("PostgreSql", false)]
    public async Task Validate_explains_the_incompatible_history_without_recommending_apply(string provider, bool hasHistory)
    {
        var database = await servers.CreateAsync(provider);
        await CreateOtherPreviewAsync(database, hasHistory);
        var before = await database.DescribeAsync();
        using var commands = new CommandLog(database.Name);

        var (exitCode, response) = await RunAsync("validate", database);

        Assert.Equal(EfToolingExitCode.NegativeResult, exitCode);
        Assert.Equal("pending-migrations", response.GetProperty("error").GetProperty("code").GetString());
        var message = response.GetRawText();
        Assert.Contains("Use a new database", message, StringComparison.Ordinal);
        Assert.Contains(Module, message, StringComparison.Ordinal);
        Assert.DoesNotContain("persistence apply", message, StringComparison.Ordinal);
        Assert.DoesNotContain("AutoMigrate", message, StringComparison.Ordinal);
        Assert.NotEmpty(commands.Statements);
        Assert.Empty(commands.Changes);
        Assert.Equal(before, await database.DescribeAsync());
        if (database.Secret is { } secret) Assert.DoesNotContain(secret, response.GetRawText(), StringComparison.Ordinal);
    }

    [SkippableTheory]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    public async Task Apply_creates_a_new_store_and_accepts_it_again(string provider)
    {
        var database = await servers.CreateAsync(provider);
        using var commands = new CommandLog(database.Name);

        var first = await RunAsync("apply", database);
        // The log sees the statements that create tables, so an empty one elsewhere means that none ran.
        Assert.Contains(commands.Changes, statement => statement.Contains("CREATE TABLE \"KernelStoreVersions\"", StringComparison.Ordinal));
        var created = await database.DescribeAsync();
        var second = await RunAsync("apply", database);

        Assert.Equal(EfToolingExitCode.Success, first.ExitCode);
        Assert.Single(Applied(first.Response));
        Assert.Equal(EfToolingExitCode.Success, second.ExitCode);
        Assert.Empty(Applied(second.Response));
        Assert.Contains("KernelStoreVersions", created);
        Assert.Equal(created, await database.DescribeAsync());
        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("validate", database)).ExitCode);
    }

    [SkippableTheory]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    public async Task Apply_ignores_the_migration_history_of_another_module(string provider)
    {
        var database = await servers.CreateAsync(provider);
        var other = EfMigrationsHistory.TableName("SomeoneElse");
        await database.ExecuteAsync($"""
            CREATE TABLE "{other}" ("MigrationId" varchar(150) NOT NULL PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
            INSERT INTO "{other}" VALUES ('{OtherInitial}', '10.0.0');
            CREATE TABLE "Orders" ("Id" integer NOT NULL PRIMARY KEY);
            """);

        var (exitCode, response) = await RunAsync("apply", database);

        Assert.Equal(EfToolingExitCode.Success, exitCode);
        Assert.Single(Applied(response));
        Assert.Equal([OtherInitial], await database.RowsAsync($"""SELECT "MigrationId" FROM "{other}" """));
        Assert.Contains("Orders", await database.DescribeAsync());
    }

    [SkippableTheory]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    public async Task Validate_still_reports_the_pending_migration_of_an_empty_database(string provider)
    {
        var database = await servers.CreateAsync(provider);

        var (exitCode, response) = await RunAsync("validate", database);

        Assert.Equal(EfToolingExitCode.NegativeResult, exitCode);
        Assert.Equal("pending-migrations", response.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("persistence apply", response.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Use a new database", response.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("KernelStoreVersions", await database.DescribeAsync());
    }

    /// <summary>The engine has one migration today. Two of the test's own stand in for a build that adds one.</summary>
    [SkippableTheory]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    public async Task A_later_migration_of_the_same_history_is_applied(string provider)
    {
        var database = await servers.CreateAsync(provider);
        await database.ExecuteAsync($"""
            CREATE TABLE "KernelStoreVersions" ("Id" integer NOT NULL PRIMARY KEY);
            CREATE TABLE "{History}" ("MigrationId" varchar(150) NOT NULL PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
            INSERT INTO "{History}" VALUES ('{TestMigrations.Initial}', '10.0.0');
            """);
        await using var context = TestMigrations.Open(provider, database.ConnectionString);

        await EfDatabaseMigrator.ApplyAsync(context, EfRelationalProviderBinding.ExpectedProviderName(provider));

        Assert.Equal([TestMigrations.Initial, TestMigrations.Later], await context.Database.GetAppliedMigrationsAsync());
        Assert.Contains("AddedLater", await database.DescribeAsync());
    }

    [SkippableTheory]
    [InlineData("Sqlite")]
    [InlineData("PostgreSql")]
    public async Task Cancelling_during_the_check_cancels_the_command(string provider)
    {
        var database = await servers.CreateAsync(provider);
        await CreateOtherPreviewAsync(database, hasHistory: true);
        using var cancellation = new CancellationTokenSource();
        using var commands = new CommandLog(database.Name, statement =>
        {
            if (statement.Contains("KernelStoreVersions", StringComparison.Ordinal)) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync("apply", database, cancellation.Token));

        Assert.NotEmpty(commands.Statements);
        Assert.Empty(commands.Changes);
    }

    /// <summary>A store with this build's tables whose history another build wrote, or that has no history at all.</summary>
    private static async Task CreateOtherPreviewAsync(Database database, bool hasHistory)
    {
        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("apply", database)).ExitCode);
        await database.ExecuteAsync(hasHistory
            ? $"""UPDATE "{History}" SET "MigrationId" = '{OtherInitial}'"""
            : $"""DROP TABLE "{History}" """);
    }

    private static string[] Applied(JsonElement response) =>
        [.. response.GetProperty("apply").GetProperty("modules").EnumerateArray().Single().GetProperty("applied").EnumerateArray().Select(id => id.GetString()!)];

    /// <summary>Runs the command as the CLI's worker does: a request in, a response and its exit code out.</summary>
    private static async Task<(int ExitCode, JsonElement Response)> RunAsync(string command, Database database, CancellationToken token = default)
    {
        using var request = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            command,
            provider = database.Provider,
            selection = new { kind = "modules", modules = new[] { Module } },
            connection = database.ConnectionString
        }));
        using var response = new MemoryStream();
        var exitCode = await EfToolingHost.RunAsync(request, response, [typeof(ActorFoundationDbContext).Assembly], token);
        using var document = JsonDocument.Parse(response.ToArray());
        return (exitCode, document.RootElement.Clone());
    }

    /// <summary>Every statement EF starts on one database, whichever context sends it. The command makes its own contexts, so no interceptor reaches them.</summary>
    private sealed class CommandLog : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly ConcurrentQueue<string> statements = new();
        private readonly ConcurrentBag<IDisposable> subscriptions = [];
        private readonly string database;
        private readonly Action<string>? starting;

        public CommandLog(string database, Action<string>? starting = null)
        {
            this.database = database;
            this.starting = starting;
            subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        }

        public string[] Statements => [.. statements];

        public string[] Changes => [.. statements.Where(statement => !statement.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))];

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == DbLoggerCategory.Name) subscriptions.Add(listener.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> entry)
        {
            if (entry.Key != RelationalEventId.CommandExecuting.Name || entry.Value is not CommandEventData { Command: { Connection: { } connection } command } ||
                !connection.DataSource.Contains(database, StringComparison.Ordinal) && database != connection.Database)
                return;
            statements.Enqueue(command.CommandText);
            starting?.Invoke(command.CommandText);
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }

        public void Dispose()
        {
            foreach (var subscription in subscriptions) subscription.Dispose();
        }
    }

    /// <param name="Name">Unique. Its connections report it as their database, or within their data source on SQLite.</param>
    public sealed record Database(string Provider, string ConnectionString, string Name, string? Secret)
    {
        private bool IsSqlite => Provider == "Sqlite";

        /// <summary>The tables and the engine's migration history.</summary>
        public async Task<string[]> DescribeAsync()
        {
            var tables = await RowsAsync(IsSqlite ? "SELECT name FROM sqlite_schema WHERE type = 'table'" : "SELECT tablename::text FROM pg_tables WHERE schemaname = 'public'");
            var history = tables.Contains(History) ? await RowsAsync($"""SELECT "MigrationId" FROM "{History}" """) : [];
            return [.. tables.Concat(history).Order(StringComparer.Ordinal)];
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }

        public async Task<string[]> RowsAsync(string sql)
        {
            await using var connection = await OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await using var reader = await command.ExecuteReaderAsync();
            var rows = new List<string>();
            while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
            return [.. rows];
        }

        private async Task<DbConnection> OpenAsync()
        {
            DbConnection connection = IsSqlite ? new SqliteConnection(ConnectionString) : new NpgsqlConnection(ConnectionString);
            await connection.OpenAsync();
            return connection;
        }
    }

    /// <summary>A new database for each test, on one PostgreSQL server that starts with the first test that needs it.</summary>
    public sealed class Servers : IAsyncLifetime
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("elsa-persistence-command-");
        private PostgreSqlContainer? container;

        public Task InitializeAsync() => Task.CompletedTask;

        public async Task DisposeAsync()
        {
            folder.Delete(recursive: true);
            if (container is not null) await container.DisposeAsync();
        }

        public async Task<Database> CreateAsync(string provider)
        {
            var name = "store_" + Guid.NewGuid().ToString("N");
            if (provider == "Sqlite")
            {
                var path = Path.Combine(folder.FullName, name + ".db");
                return new(provider, $"Data Source={path};Pooling=False", name, Secret: null);
            }

            var server = new NpgsqlConnectionStringBuilder((container ??= await StartAsync()).GetConnectionString()) { Pooling = false };
            var secret = server.Password!;
            await new Database(provider, server.ConnectionString, server.Database!, secret).ExecuteAsync($"CREATE DATABASE {name}");
            server.Database = name;
            return new(provider, server.ConnectionString, name, secret);
        }

        private static async Task<PostgreSqlContainer> StartAsync()
        {
            try
            {
                var started = new PostgreSqlBuilder("postgres:17-alpine").WithPassword("not-in-any-message").Build();
                await started.StartAsync();
                return started;
            }
            catch (Exception exception) when (Environment.GetEnvironmentVariable("ELSA_ACTOR_FOUNDATION_REQUIRE_POSTGRES") is not ("1" or "true"))
            {
                throw new SkipException($"PostgreSQL unavailable: {exception.Message}");
            }
        }
    }
}

/// <summary>A first migration that a store already has, and a later one that it does not.</summary>
internal static class TestMigrations
{
    public const string Initial = "20260101000000_Initial", Later = "20260101000001_Later";

    public static ActorFoundationDbContext Open(string provider, string connectionString) => provider == "Sqlite"
        ? new ActorFoundationSqliteDbContext(Bind<ActorFoundationSqliteDbContext>(provider, connectionString))
        : new ActorFoundationPostgreSqlDbContext(Bind<ActorFoundationPostgreSqlDbContext>(provider, connectionString));

    private static DbContextOptions<TContext> Bind<TContext>(string provider, string connectionString) where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.UseMigrationsFrom(builder, provider, connectionString, ActorFoundationEfModule.HistoryTableName, typeof(TestMigrations).Assembly);
        return builder.Options;
    }
}

public abstract class TestInitialMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => throw new InvalidOperationException("The store already has this migration.");
}

public abstract class TestLaterMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable("AddedLater", table => new { Id = table.Column<int>() }, constraints: table => table.PrimaryKey("PK_AddedLater", row => row.Id));
}

[DbContext(typeof(ActorFoundationSqliteDbContext)), Migration(TestMigrations.Initial)]
public sealed class SqliteTestInitialMigration : TestInitialMigration;

[DbContext(typeof(ActorFoundationSqliteDbContext)), Migration(TestMigrations.Later)]
public sealed class SqliteTestLaterMigration : TestLaterMigration;

[DbContext(typeof(ActorFoundationPostgreSqlDbContext)), Migration(TestMigrations.Initial)]
public sealed class PostgreSqlTestInitialMigration : TestInitialMigration;

[DbContext(typeof(ActorFoundationPostgreSqlDbContext)), Migration(TestMigrations.Later)]
public sealed class PostgreSqlTestLaterMigration : TestLaterMigration;
