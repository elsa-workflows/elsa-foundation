using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.Tooling;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>
/// <c>dotnet elsa persistence</c> on the engine's store (#6906). The command migrates without the engine's own start, so it has to
/// refuse a store of another Elsa preview by itself, before it changes anything.
/// </summary>
[Collection(nameof(TestServers))]
public sealed class PersistenceCommandTests(TestServers servers)
{
    private const string Module = EngineEfModule.ModuleName;

    public static IEnumerable<object[]> Providers => TestServers.Providers.Select(provider => new object[] { provider });

    public static IEnumerable<object[]> IncompatibleStores =>
        from provider in TestServers.Providers
        from difference in StoreDamage.All
        select new object[] { provider, difference };

    [SkippableTheory]
    [MemberData(nameof(IncompatibleStores))]
    public async Task Apply_refuses_an_incompatible_store_before_it_changes_anything(string provider, string difference)
    {
        var database = await servers.CreateAsync(provider);
        await CreateIncompatibleAsync(database, difference);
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
    [MemberData(nameof(IncompatibleStores))]
    public async Task Validate_explains_the_incompatible_store_without_recommending_apply(string provider, string difference)
    {
        var database = await servers.CreateAsync(provider);
        await CreateIncompatibleAsync(database, difference);
        var before = await database.DescribeAsync();
        using var commands = new CommandLog(database.Name);

        var (exitCode, response) = await RunAsync("validate", database);

        Assert.Equal(EfToolingExitCode.NegativeResult, exitCode);
        Assert.Equal("incompatible-store", response.GetProperty("error").GetProperty("code").GetString());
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
    [MemberData(nameof(Providers))]
    public async Task Apply_creates_a_new_store_and_accepts_it_again(string provider)
    {
        var database = await servers.CreateAsync(provider);
        using var commands = new CommandLog(database.Name);

        var first = await RunAsync("apply", database);
        // The log sees the statements that create tables, so an empty one elsewhere means that none ran.
        Assert.Contains(commands.Changes, statement => Regex.IsMatch(statement, @"CREATE TABLE \W?elsa_engine_store_version"));
        var created = await database.DescribeAsync();
        var second = await RunAsync("apply", database);

        Assert.Equal(EfToolingExitCode.Success, first.ExitCode);
        Assert.Single(Applied(first.Response));
        Assert.Equal(EfToolingExitCode.Success, second.ExitCode);
        Assert.Empty(Applied(second.Response));
        Assert.Contains("elsa_engine_store_version", created);
        Assert.Equal(created, await database.DescribeAsync());
        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("validate", database)).ExitCode);
    }

    /// <summary>MySQL shows others a migration that is half applied: the version marker comes before the migration's history row.</summary>
    [SkippableTheory]
    [MemberData(nameof(Providers))]
    public async Task A_host_that_starts_while_another_one_migrates_waits_for_it(string provider)
    {
        var database = await servers.CreateAsync(provider);
        Task<(int ExitCode, JsonElement Response)>? second = null;
        using var commands = new CommandLog(database.Name, statement =>
        {
            if (second is not null || !statement.Contains("INDEX", StringComparison.Ordinal) || !statement.StartsWith("CREATE", StringComparison.Ordinal)) return;
            second = Task.Run(() => RunAsync("apply", database));
            // Holds the migration here long enough for the other host to look at the store.
            Thread.Sleep(TimeSpan.FromSeconds(2));
        });

        var first = await RunAsync("apply", database);

        Assert.Equal(EfToolingExitCode.Success, first.ExitCode);
        var (exitCode, response) = await second!;
        Assert.True(exitCode == EfToolingExitCode.Success, response.GetRawText());
    }

    [SkippableTheory]
    [MemberData(nameof(Providers))]
    public async Task Apply_ignores_the_migration_history_of_another_module(string provider)
    {
        var database = await servers.CreateAsync(provider);
        var other = EfMigrationsHistory.TableName("SomeoneElse");
        await database.ExecuteAsync($"""
            CREATE TABLE "{other}" ("MigrationId" varchar(150) NOT NULL PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
            INSERT INTO "{other}" VALUES ('{StoreDamage.OtherInitial}', '10.0.0');
            CREATE TABLE "Orders" ("Id" integer NOT NULL PRIMARY KEY);
            """);

        var (exitCode, response) = await RunAsync("apply", database);

        Assert.Equal(EfToolingExitCode.Success, exitCode);
        Assert.Single(Applied(response));
        Assert.Equal([StoreDamage.OtherInitial], await database.RowsAsync($"""SELECT "MigrationId" FROM "{other}" """));
        Assert.Contains("Orders", await database.DescribeAsync());
    }

    [SkippableTheory]
    [MemberData(nameof(Providers))]
    public async Task Validate_still_reports_the_pending_migration_of_an_empty_database(string provider)
    {
        var database = await servers.CreateAsync(provider);

        var (exitCode, response) = await RunAsync("validate", database);

        Assert.Equal(EfToolingExitCode.NegativeResult, exitCode);
        Assert.Equal("pending-migrations", response.GetProperty("error").GetProperty("code").GetString());
        Assert.Contains("persistence apply", response.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Use a new database", response.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("elsa_engine_store_version", await database.DescribeAsync());
    }

    /// <summary>The engine has one migration today. Two of the test's own stand in for a build that adds one.</summary>
    [SkippableTheory]
    [MemberData(nameof(Providers))]
    public async Task A_later_migration_of_the_same_history_is_applied(string provider)
    {
        var database = await servers.CreateAsync(provider);
        await database.ExecuteAsync($"""
            CREATE TABLE "elsa_engine_store_version" ("Id" integer NOT NULL PRIMARY KEY, "StoreSchema" integer NOT NULL, "MessageProtocol" integer NOT NULL, "JournalCodec" integer NOT NULL);
            INSERT INTO "elsa_engine_store_version" VALUES (1, {EngineEfModule.StoreSchema}, {EngineEfModule.MessageProtocol}, {EngineEfModule.JournalCodec});
            CREATE TABLE "{EngineEfModule.HistoryTableName}" ("MigrationId" varchar(150) NOT NULL PRIMARY KEY, "ProductVersion" varchar(32) NOT NULL);
            INSERT INTO "{EngineEfModule.HistoryTableName}" VALUES ('{TestMigrations.Initial}', '10.0.0');
            """);
        await using var context = TestMigrations.Open(provider, database.ConnectionString);

        await EfDatabaseMigrator.ApplyAsync(context, EfRelationalProviderBinding.ExpectedProviderName(provider));

        Assert.Equal([TestMigrations.Initial, TestMigrations.Later], await context.Database.GetAppliedMigrationsAsync());
        Assert.Contains("AddedLater", await database.DescribeAsync());
    }

    [SkippableTheory]
    [MemberData(nameof(Providers))]
    public async Task Cancelling_during_the_check_cancels_the_command(string provider)
    {
        var database = await servers.CreateAsync(provider);
        await CreateIncompatibleAsync(database, StoreDamage.OtherVersion);
        using var cancellation = new CancellationTokenSource();
        using var commands = new CommandLog(database.Name, statement =>
        {
            if (statement.Contains("elsa_engine_store_version", StringComparison.Ordinal)) cancellation.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync("apply", database, cancellation.Token));

        Assert.NotEmpty(commands.Statements);
        Assert.Empty(commands.Changes);
    }

    /// <summary>A rolling upgrade: the first new host has migrated, and hosts of this build start again beside it.</summary>
    [SkippableTheory]
    [MemberData(nameof(Providers))]
    public async Task A_newer_migration_that_keeps_the_version_is_accepted(string provider)
    {
        var database = await servers.CreateAsync(provider);
        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("apply", database)).ExitCode);
        await database.ExecuteAsync(StoreDamage.NewerMigration);

        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("validate", database)).ExitCode);
        var (exitCode, response) = await RunAsync("apply", database);

        Assert.Equal(EfToolingExitCode.Success, exitCode);
        Assert.Empty(Applied(response));
    }

    [SkippableTheory]
    [InlineData("apply", "READ_COMMITTED_SNAPSHOT")]
    [InlineData("validate", "ALLOW_SNAPSHOT_ISOLATION")]
    public async Task SQL_Server_without_a_setting_is_refused_with_the_command_that_turns_it_on(string command, string setting)
    {
        var database = await servers.CreateAsync("SqlServer");
        await database.ExecuteAsync($"ALTER DATABASE [{database.Name}] SET {setting} OFF");

        var (exitCode, response) = await RunAsync(command, database);

        Assert.NotEqual(EfToolingExitCode.Success, exitCode);
        Assert.Contains($"ALTER DATABASE [{database.Name}] SET {setting} ON;", response.GetRawText(), StringComparison.Ordinal);
        Assert.Empty(await database.DescribeAsync());
    }

    /// <summary>The engine names no schema in its statements, so on SQL Server the default schema of its user must be the configured one.</summary>
    [SkippableFact]
    public async Task SQL_Server_refuses_a_host_whose_user_looks_in_another_schema()
    {
        const string schema = "elsa";
        var database = await servers.CreateAsync("SqlServer");
        var asOwner = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(database));
        Assert.Contains("connect as a user of its own with default schema 'elsa'", asOwner.Message, StringComparison.Ordinal);

        var user = "host_" + Guid.NewGuid().ToString("N");
        await database.ExecuteAsync($"CREATE LOGIN {user} WITH PASSWORD = '{database.Secret}'; CREATE USER {user} FOR LOGIN {user}; ALTER ROLE db_owner ADD MEMBER {user};");
        var host = database with { ConnectionString = new SqlConnectionStringBuilder(database.ConnectionString) { UserID = user }.ConnectionString };
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(host));
        Assert.Empty(await database.DescribeAsync());

        await database.ExecuteAsync(refused.Message[refused.Message.IndexOf("ALTER USER", StringComparison.Ordinal)..]);
        await StartAsync(host);

        Assert.Contains("elsa_engine_store_version", await database.RowsAsync($"SELECT name FROM sys.tables WHERE SCHEMA_NAME(schema_id) = '{schema}'"));

        static Task StartAsync(TestDatabase database) => EngineMigrations.ApplyAsync(database.Provider, database.ConnectionString, new(), schema);
    }

    /// <summary>EF would create the database without one of the settings, and the next command would refuse it.</summary>
    [SkippableFact]
    public async Task SQL_Server_without_the_database_is_refused_with_the_commands_that_create_it()
    {
        var database = await servers.CreateAsync("SqlServer");
        var server = database with { ConnectionString = new SqlConnectionStringBuilder(database.ConnectionString) { InitialCatalog = "master" }.ConnectionString };
        await server.ExecuteAsync($"DROP DATABASE [{database.Name}]");

        var (_, refused) = await RunAsync("apply", database);

        var message = refused.GetProperty("error").GetProperty("message").GetString()!;
        await server.ExecuteAsync(message[message.IndexOf("CREATE DATABASE", StringComparison.Ordinal)..]);
        var (exitCode, _) = await RunAsync("apply", database);
        Assert.Equal(EfToolingExitCode.Success, exitCode);
    }

    /// <summary>PostgreSQL creates tables in the first schema of the search path, and finds existing ones in any of them.</summary>
    [SkippableFact]
    public async Task Apply_creates_the_store_beside_another_schema_with_a_table_of_the_same_name()
    {
        var database = await servers.CreateAsync("PostgreSql");
        await database.ExecuteAsync("CREATE TABLE \"elsa_engine_message\" (); CREATE SCHEMA engine;");

        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("apply", InEngineSchema(database))).ExitCode);

        Assert.Contains("elsa_engine_store_version", await database.RowsAsync("SELECT tablename::text FROM pg_tables WHERE schemaname = 'engine'"));
        Assert.DoesNotContain("elsa_engine_store_version", await database.DescribeAsync());
    }

    /// <summary>A configured schema is the only one the command looks in, and it may need quotes.</summary>
    [SkippableFact]
    public async Task A_configured_schema_holds_the_store_whatever_the_default_one_holds()
    {
        const string schema = "Engine";
        var database = await servers.CreateAsync("PostgreSql");
        await CreateIncompatibleAsync(database, StoreDamage.OtherVersion);
        var before = await database.DescribeAsync();

        Assert.Equal(EfToolingExitCode.NegativeResult, (await RunAsync("validate", database, schema: schema)).ExitCode);
        Assert.NotEmpty(Applied((await RunAsync("apply", database, schema: schema)).Response));
        Assert.Empty(Applied((await RunAsync("apply", database, schema: schema)).Response));
        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("validate", database, schema: schema)).ExitCode);

        Assert.Contains("elsa_engine_store_version", await database.RowsAsync($"SELECT tablename::text FROM pg_tables WHERE schemaname = '{schema}'"));
        Assert.Equal(before, await database.DescribeAsync());
    }

    [SkippableTheory]
    [InlineData(null, EfToolingExitCode.Success)]
    [InlineData(StoreDamage.OtherVersion, EfToolingExitCode.NegativeResult)]
    public async Task Validate_judges_the_store_that_a_later_schema_holds(string? difference, int expected)
    {
        var database = await servers.CreateAsync("PostgreSql");
        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("apply", database)).ExitCode);
        await database.ExecuteAsync("CREATE SCHEMA engine;" + (difference is null ? "" : StoreDamage.Sql(difference)));

        Assert.Equal(expected, (await RunAsync("validate", InEngineSchema(database))).ExitCode);
    }

    private static TestDatabase InEngineSchema(TestDatabase database) =>
        database with { ConnectionString = new NpgsqlConnectionStringBuilder(database.ConnectionString) { SearchPath = "engine,public" }.ConnectionString };

    /// <summary>A store of this build with one difference that another build, or damage, would leave.</summary>
    private static async Task CreateIncompatibleAsync(TestDatabase database, string difference)
    {
        Assert.Equal(EfToolingExitCode.Success, (await RunAsync("apply", database)).ExitCode);
        await database.ExecuteAsync(StoreDamage.Sql(difference));
    }

    private static string[] Applied(JsonElement response) =>
        [.. response.GetProperty("apply").GetProperty("modules").EnumerateArray().Single().GetProperty("applied").EnumerateArray().Select(id => id.GetString()!)];

    /// <summary>Runs the command as the CLI's worker does: a request in, a response and its exit code out.</summary>
    private static async Task<(int ExitCode, JsonElement Response)> RunAsync(string command, TestDatabase database, CancellationToken token = default,
        string? schema = null)
    {
        using var request = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
        {
            version = 1,
            command,
            provider = database.Provider,
            selection = new { kind = "modules", modules = new[] { Module } },
            connection = database.ConnectionString,
            schema
        }));
        using var response = new MemoryStream();
        var exitCode = await EfToolingHost.RunAsync(request, response, [typeof(EngineDbContext).Assembly], token);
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
}

/// <summary>What another build of Elsa, or damage, would leave in a store. The SQL runs on every database.</summary>
internal static class StoreDamage
{
    public const string OtherInitial = "20000101000000_Initial";
    public const string NoHistory = "no history", OtherHistory = "other history", OtherVersion = "other version", NoVersion = "no version",
        NewerVersion = "newer migration and version";

    public static readonly string[] All = [NoHistory, OtherHistory, OtherVersion, NoVersion, NewerVersion];

    private static readonly string History = EngineEfModule.HistoryTableName;

    public static readonly string NewerMigration = $"""INSERT INTO "{History}" VALUES ('20990101000000_Newer', '10.0.0');""";

    public static string Sql(string difference) => difference switch
    {
        NoHistory => $"""DROP TABLE "{History}" """,
        OtherHistory => $"""UPDATE "{History}" SET "MigrationId" = '{OtherInitial}'""",
        OtherVersion => """UPDATE "elsa_engine_store_version" SET "MessageProtocol" = "MessageProtocol" - 1""",
        NoVersion => """DELETE FROM "elsa_engine_store_version" """,
        NewerVersion => NewerMigration + """UPDATE "elsa_engine_store_version" SET "MessageProtocol" = "MessageProtocol" + 1""",
        _ => throw new ArgumentOutOfRangeException(nameof(difference), difference, null)
    };
}

/// <summary>A first migration that a store already has, and a later one that it does not.</summary>
internal static class TestMigrations
{
    public const string Initial = "20260101000000_Initial", Later = "20260101000001_Later";

    public static EngineDbContext Open(string provider, string connectionString, Assembly? migrations = null) => provider switch
    {
        "Sqlite" => new EngineSqliteDbContext(Bind<EngineSqliteDbContext>(provider, connectionString, migrations)),
        "PostgreSql" => new EnginePostgreSqlDbContext(Bind<EnginePostgreSqlDbContext>(provider, connectionString, migrations)),
        "SqlServer" => new EngineSqlServerDbContext(Bind<EngineSqlServerDbContext>(provider, connectionString, migrations)),
        _ => new EngineMySqlDbContext(Bind<EngineMySqlDbContext>(provider, connectionString, migrations))
    };

    private static DbContextOptions<TContext> Bind<TContext>(string provider, string connectionString, Assembly? migrations) where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.UseMigrationsFrom(builder, provider, connectionString, EngineEfModule.HistoryTableName,
            migrations ?? typeof(TestMigrations).Assembly);
        return builder.Options;
    }
}

public abstract class TestMigration : Migration
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder) => LaterMigration.BuildVersionModel(modelBuilder, EngineEfModule.MessageProtocol);
}

public abstract class TestInitialMigration : TestMigration
{
    protected override void Up(MigrationBuilder migrationBuilder) => throw new InvalidOperationException("The store already has this migration.");
}

public abstract class TestLaterMigration : TestMigration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable("AddedLater", table => new { Id = table.Column<int>() }, constraints: table => table.PrimaryKey("PK_AddedLater", row => row.Id));
}

[DbContext(typeof(EngineSqliteDbContext)), Migration(TestMigrations.Initial)]
public sealed class SqliteTestInitialMigration : TestInitialMigration;

[DbContext(typeof(EngineSqliteDbContext)), Migration(TestMigrations.Later)]
public sealed class SqliteTestLaterMigration : TestLaterMigration;

[DbContext(typeof(EnginePostgreSqlDbContext)), Migration(TestMigrations.Initial)]
public sealed class PostgreSqlTestInitialMigration : TestInitialMigration;

[DbContext(typeof(EnginePostgreSqlDbContext)), Migration(TestMigrations.Later)]
public sealed class PostgreSqlTestLaterMigration : TestLaterMigration;

[DbContext(typeof(EngineSqlServerDbContext)), Migration(TestMigrations.Initial)]
public sealed class SqlServerTestInitialMigration : TestInitialMigration;

[DbContext(typeof(EngineSqlServerDbContext)), Migration(TestMigrations.Later)]
public sealed class SqlServerTestLaterMigration : TestLaterMigration;

[DbContext(typeof(EngineMySqlDbContext)), Migration(TestMigrations.Initial)]
public sealed class MySqlTestInitialMigration : TestInitialMigration;

[DbContext(typeof(EngineMySqlDbContext)), Migration(TestMigrations.Later)]
public sealed class MySqlTestLaterMigration : TestLaterMigration;
