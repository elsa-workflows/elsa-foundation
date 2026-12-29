using System.Data.Common;
using System.Text;
using DotNet.Testcontainers.Containers;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using MySql.Data.MySqlClient;
using Npgsql;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <param name="Name">Unique. Its connections report it as their database, or within their data source on SQLite.</param>
public sealed record TestDatabase(string Provider, string ConnectionString, string Name, string? Secret)
{
    /// <summary>The tables and the engine's migration history.</summary>
    public async Task<string[]> DescribeAsync()
    {
        var tables = await RowsAsync(Provider switch
        {
            "Sqlite" => "SELECT name FROM sqlite_schema WHERE type = 'table'",
            "PostgreSql" => "SELECT tablename::text FROM pg_tables WHERE schemaname = 'public'",
            "SqlServer" => "SELECT name FROM sys.tables",
            _ => "SELECT table_name FROM information_schema.tables WHERE table_schema = DATABASE()"
        });
        var history = EngineEfModule.HistoryTableName;
        var applied = tables.Contains(history) ? await RowsAsync($"""SELECT "MigrationId" FROM "{history}" """) : [];
        return [.. tables.Concat(applied).Order(StringComparer.Ordinal)];
    }

    /// <summary>Runs SQL that quotes names with double quotes, on every database.</summary>
    public async Task ExecuteAsync(string sql)
    {
        await using var connection = await OpenAsync();
        await ExecuteAsync(connection, sql);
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
        DbConnection connection = Provider switch
        {
            "Sqlite" => new SqliteConnection(ConnectionString),
            "PostgreSql" => new NpgsqlConnection(ConnectionString),
            "SqlServer" => new SqlConnection(ConnectionString),
            _ => new MySqlConnection(ConnectionString)
        };
        await connection.OpenAsync();
        if (Provider == "MySql") await ExecuteAsync(connection, "SET sql_mode = CONCAT(@@sql_mode, ',ANSI_QUOTES')");
        return connection;
    }

    private static async Task ExecuteAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }
}

[CollectionDefinition(nameof(TestServers))]
public sealed class TestServersCollection : ICollectionFixture<TestServers>;

/// <summary>A new database for each test. Each server starts with the first test that needs it.</summary>
public sealed class TestServers : IAsyncLifetime
{
    public static readonly string[] Providers = ["Sqlite", "PostgreSql", "SqlServer", "MySql"];

    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("elsa-engine-schema-");
    private readonly Dictionary<string, IContainer> containers = [];
    // SQL Server demands capitals and digits.
    private readonly string password = "Aa1" + Guid.NewGuid().ToString("N");

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        folder.Delete(recursive: true);
        foreach (var container in containers.Values) await container.DisposeAsync();
    }

    public async Task<TestDatabase> CreateAsync(string provider)
    {
        // The percent sign is special in the errors of SQL Server.
        var name = "store_%_" + Guid.NewGuid().ToString("N");
        if (provider == "Sqlite")
        {
            var path = Path.Combine(folder.FullName, name + ".db");
            return new(provider, $"Data Source={path};Pooling=False", name, Secret: null);
        }

        var server = await ServerAsync(provider);
        await new TestDatabase(provider, Connection(null), name, password).ExecuteAsync(
            $"""CREATE DATABASE "{name}";""" + (provider == "SqlServer" ? $"ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT ON; ALTER DATABASE [{name}] SET ALLOW_SNAPSHOT_ISOLATION ON;" : ""));
        return new(provider, Connection(name), name, password);

        string Connection(string? database) => provider switch
        {
            "PostgreSql" => new NpgsqlConnectionStringBuilder(((PostgreSqlContainer)server).GetConnectionString()) { Pooling = false, Database = database ?? "postgres" }.ConnectionString,
            "SqlServer" => new SqlConnectionStringBuilder(((MsSqlContainer)server).GetConnectionString()) { Pooling = false, InitialCatalog = database ?? "master" }.ConnectionString,
            _ => new MySqlConnectionStringBuilder(((MySqlContainer)server).GetConnectionString()) { Pooling = false, Database = database ?? "mysql" }.ConnectionString
        };
    }

    /// <summary>Runs a script with <c>sqlcmd</c> or <c>mysql</c>, as an operator would, and returns what the client printed.</summary>
    public async Task<(long ExitCode, string Output)> RunScriptAsync(TestDatabase database, string script)
    {
        var server = await ServerAsync(database.Provider);
        const string path = "/tmp/elsa.sql";
        await server.CopyAsync(Encoding.UTF8.GetBytes(script), path);
        var client = database.Provider == "SqlServer"
            ? $"/opt/mssql-tools18/bin/sqlcmd -C -U sa -P '{password}' -d '{database.Name}' -i {path}"
            : $"mysql -uroot -p{password} '{database.Name}' < {path}";
        var result = await server.ExecAsync(["/bin/sh", "-c", client]);
        return (result.ExitCode ?? -1, result.Stdout + result.Stderr);
    }

    private async Task<IContainer> ServerAsync(string provider)
    {
        if (containers.TryGetValue(provider, out var running)) return running;
        try
        {
            IContainer container = provider switch
            {
                "PostgreSql" => new PostgreSqlBuilder("postgres:17-alpine").WithPassword(password).Build(),
                "SqlServer" => new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-CU18-ubuntu-22.04").WithPassword(password).Build(),
                "MySql" => new MySqlBuilder("mysql:8.4.11@sha256:85b9bf2e29cf836ecb8c2a15a935d4ba0c606631dff1dd79531a11983c638f2a").WithUsername("root").WithPassword(password).Build(),
                _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
            };
            await container.StartAsync();
            return containers[provider] = container;
        }
        catch (Exception exception) when (Environment.GetEnvironmentVariable("ELSA_ENGINE_REQUIRE_DATABASES") is not ("1" or "true"))
        {
            throw new SkipException($"{provider} unavailable: {exception.Message}");
        }
    }
}
