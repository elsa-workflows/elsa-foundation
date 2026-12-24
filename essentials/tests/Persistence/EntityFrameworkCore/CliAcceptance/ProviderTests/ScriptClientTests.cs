using System.Text;
using DotNet.Testcontainers.Containers;
using Elsa.Persistence.EntityFrameworkCore.Migrations.ProviderTests;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.CliAcceptance.ProviderTests;

/// <summary>
/// Runs the generated scripts with the clients an operator uses, without any of their safety options (#7149). A .NET client stops at the
/// first error by itself, so only these clients show a script that carries on.
/// </summary>
public sealed class ScriptClientTests
{
    // Its migrations need QUOTED_IDENTIFIER, and it has more than one migration that creates tables.
    private const string Module = "Workflows.Runtime";
    private const string HistoryTable = "__EFMigrationsHistory_ElsaRuntime";

    // Neither table is in the first migration, and the last one is in a later migration than the other.
    private const string LaterTable = "elsa_runtime_kernel_executable_protection";
    private const string LastTable = "elsa_runtime_registered_wait_ack";

    [SkippableFact]
    public async Task Sqlcmd_reports_a_failed_script_and_undoes_it()
    {
        await using var container = await ProviderDatabase.StartOrSkipAsync("SqlServer", async () =>
        {
            var server = new MsSqlBuilder(ProviderDatabase.SqlServerImage).Build();
            await server.StartAsync();
            return server;
        });

        var client = new Client(container, "SqlServer", "master", "TABLE_CATALOG = DB_NAME()",
            (database, path) => $"/opt/mssql-tools18/bin/sqlcmd -C -h -1 -W -U sa -P '{MsSqlBuilder.DefaultPassword}' -d {database} -i {path}");
        await RunAsync(client);

        // The migrations before the one that failed stay, and the ones after it don't run.
        await client.FailsWithTableInTheWayAsync("later", LaterTable);
        Assert.NotEqual("0", (await client.QueryAsync("later", $"SET NOCOUNT ON; SELECT COUNT(*) FROM {HistoryTable}")).Trim());
        Assert.Equal(0, await client.CountTablesAsync("later", $"TABLE_NAME = '{LastTable}'"));
    }

    [SkippableFact]
    public async Task Mysql_refuses_tables_in_the_way_before_it_changes_anything()
    {
        await using var container = await ProviderDatabase.StartOrSkipAsync("MySql", async () =>
        {
            var server = new MySqlBuilder(ProviderDatabase.MySqlImage).WithUsername("root").WithPassword("root").Build();
            await server.StartAsync();
            return server;
        });

        var client = new Client(container, "MySql", "mysql", "TABLE_SCHEMA = DATABASE()",
            (database, path) => $"mysql -N -uroot -proot {database} < {path}");
        await RunAsync(client);

        await client.FailsWithTableInTheWayAsync("later", LaterTable);
        Assert.Equal(1, await client.CountTablesAsync("later"));
    }

    private static async Task RunAsync(Client client)
    {
        var output = Directory.CreateTempSubdirectory("elsa-script-client-").FullName;
        try
        {
            var generated = DotnetElsaTool.Script(client.Provider, [Module], output);
            Assert.True(generated.ExitCode == 0, generated.Error);
            await client.CopyScriptAsync(Assert.Single(Directory.EnumerateFiles(output, "*.sql")));
        }
        finally
        {
            Directory.Delete(output, recursive: true);
        }

        // A new database, and the same script again.
        await client.CreateDatabaseAsync("installed");
        await client.SucceedsAsync("installed");
        var tables = await client.CountTablesAsync("installed");
        Assert.NotEqual(0, tables);
        await client.SucceedsAsync("installed");
        Assert.Equal(tables, await client.CountTablesAsync("installed"));

        // The tables without their migration history.
        await client.QueryAsync("installed", $"DROP TABLE {HistoryTable}");
        await client.FailsAsync("installed");
        Assert.Equal(0, await client.CountTablesAsync("installed", $"TABLE_NAME = '{HistoryTable}'"));

        // One table in the way of the first migration.
        await client.FailsWithTableInTheWayAsync("occupied", "elsa_runtime_workflow_executable");
        Assert.Equal(1, await client.CountTablesAsync("occupied"));
    }

    private sealed class Client(
        IContainer container, string provider, string systemDatabase, string inCurrentDatabase, Func<string, string, string> command)
    {
        private const string ScriptPath = "/tmp/elsa.sql";
        private const string QueryPath = "/tmp/query.sql";

        public string Provider => provider;

        public async Task CopyScriptAsync(string path) => await container.CopyAsync(await File.ReadAllBytesAsync(path), ScriptPath);

        public Task CreateDatabaseAsync(string database) => QueryAsync(systemDatabase, $"CREATE DATABASE {database}");

        public async Task SucceedsAsync(string database)
        {
            var run = await RunAsync(database, ScriptPath);
            Assert.True(run.ExitCode == 0, run.Stdout + run.Stderr);
        }

        public async Task FailsAsync(string database)
        {
            var run = await RunAsync(database, ScriptPath);
            Assert.True(run.ExitCode != 0, "The client reported success.");
        }

        public async Task FailsWithTableInTheWayAsync(string database, string table)
        {
            await CreateDatabaseAsync(database);
            await QueryAsync(database, $"CREATE TABLE {table} (id int)");
            await FailsAsync(database);
        }

        public async Task<int> CountTablesAsync(string database, string condition = "1 = 1") => int.Parse(
            (await QueryAsync(database, $"SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE {inCurrentDatabase} AND {condition}")).Split('\n')[0]);

        public async Task<string> QueryAsync(string database, string sql)
        {
            await container.CopyAsync(Encoding.UTF8.GetBytes(sql + ";\n"), QueryPath);
            var run = await RunAsync(database, QueryPath);
            Assert.True(run.ExitCode == 0, run.Stdout + run.Stderr);
            return run.Stdout;
        }

        private Task<ExecResult> RunAsync(string database, string path) => container.ExecAsync(["/bin/sh", "-c", command(database, path)]);
    }
}
