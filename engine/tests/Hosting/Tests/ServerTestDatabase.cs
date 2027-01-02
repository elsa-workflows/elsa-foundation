using System.Data;
using System.Data.Common;
using System.Text;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.Data.MySqlClient;
using Npgsql;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>
/// One empty database for one test, dropped when the test ends. It is on PostgreSQL, unless ENGINE_HOST_TEST_PROVIDER names SqlServer or MySql.
/// </summary>
internal sealed class ServerTestDatabase : IAsyncDisposable
{
    private const string ServerVariable = "ENGINE_HOST_TEST_SERVER";
    private readonly string _name;

    private ServerTestDatabase(string name) => _name = name;

    public static string Provider { get; } = Environment.GetEnvironmentVariable("ENGINE_HOST_TEST_PROVIDER") is { Length: > 0 } provider
        ? provider : "PostgreSql";

    /// <summary>The configured connection. It may create and drop databases.</summary>
    public static string Server => Environment.GetEnvironmentVariable(ServerVariable) is { Length: > 0 } server
        ? server
        : throw new InvalidOperationException($"{ServerVariable} is not set.");

    public string ConnectionString
    {
        get
        {
            var connection = new DbConnectionStringBuilder { ConnectionString = Server, ["Database"] = _name };
            if (Provider == "MySql") (connection["User Id"], connection["Password"]) = (User, User);
            return connection.ConnectionString;
        }
    }

    // MySQL refuses connections only for users without administrator rights. So each database has a user of its own there.
    private string User => _name[^32..];

    /// <summary>Skips the calling test when no database server is configured.</summary>
    public static void RequireServer() => Skip.If(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ServerVariable)),
        $"Requires {ServerVariable}: a connection that may create and drop databases.");

    /// <summary>Skips the calling test unless a PostgreSQL server is configured, for what only PostgreSQL has.</summary>
    public static void RequirePostgreSql()
    {
        RequireServer();
        Skip.If(Provider != "PostgreSql", "Requires PostgreSQL.");
    }

    /// <summary>The options of a context of the test's own.</summary>
    public static DbContextOptions<TContext> Options<TContext>(string connectionString) where TContext : DbContext
    {
        var options = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.Use(options, Provider, connectionString, HistoryRepository.DefaultTableName);
        return options.Options;
    }

    /// <summary>Reads and writes the engine's tables through their model. They exist once a host has started.</summary>
    public static EngineDbContext OpenEngine(string connectionString) => Provider switch
    {
        "SqlServer" => new EngineSqlServerDbContext(Options<EngineSqlServerDbContext>(connectionString)),
        "MySql" => new EngineMySqlDbContext(Options<EngineMySqlDbContext>(connectionString)),
        _ => new EnginePostgreSqlDbContext(Options<EnginePostgreSqlDbContext>(connectionString))
    };

    /// <summary>A connection of the test's own. It takes names in double quotes on every database.</summary>
    public static DbConnection Connect(string connectionString)
    {
        if (Provider == "SqlServer") return new SqlConnection(connectionString);
        if (Provider != "MySql") return new NpgsqlConnection(connectionString);
        // Without TLS, because Connector/NET ends the process when a test's deadline passes during the TLS handshake (https://bugs.mysql.com/bug.php?id=115572).
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            SslMode = MySqlSslMode.Disabled,
            AllowPublicKeyRetrieval = true
        }.ConnectionString);
        connection.StateChange += (_, change) =>
        {
            if (change.CurrentState != ConnectionState.Open) return;
            using var command = new MySqlCommand("SET SESSION sql_mode = CONCAT(@@sql_mode, ',ANSI_QUOTES')", connection);
            command.ExecuteNonQuery();
        };
        return connection;
    }

    public static async Task<ServerTestDatabase> CreateAsync(string prefix, CancellationToken token)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}";
        await ExecuteAsync(Server, Provider switch
        {
            "SqlServer" => $"""
                CREATE DATABASE [{name}];
                ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT ON;
                ALTER DATABASE [{name}] SET ALLOW_SNAPSHOT_ISOLATION ON;
                """,
            "MySql" => $"CREATE DATABASE `{name}`",
            _ => $"CREATE DATABASE \"{name}\""
        }, token);
        var database = new ServerTestDatabase(name);
        if (Provider == "MySql")
            await ExecuteAsync(Server, $"CREATE USER '{database.User}' IDENTIFIED BY '{database.User}'; GRANT ALL ON `{name}`.* TO '{database.User}'", token);
        return database;
    }

    /// <summary>Drops every connection and refuses new ones, as a server that restarts does. On MySQL this holds for all databases of the server.</summary>
    public async Task CloseAsync(CancellationToken token)
    {
        await ExecuteAsync(Server, Provider switch
        {
            "SqlServer" => $"ALTER DATABASE [{_name}] SET OFFLINE WITH ROLLBACK IMMEDIATE",
            "MySql" => "SET GLOBAL offline_mode = ON",
            _ => $"ALTER DATABASE \"{_name}\" WITH ALLOW_CONNECTIONS false"
        }, token);
        await CutConnectionsAsync(token);
    }

    public Task OpenAsync(CancellationToken token) => ExecuteAsync(Server, Provider switch
    {
        "SqlServer" => $"ALTER DATABASE [{_name}] SET ONLINE",
        "MySql" => "SET GLOBAL offline_mode = OFF",
        _ => $"ALTER DATABASE \"{_name}\" WITH ALLOW_CONNECTIONS true"
    }, token);

    /// <summary>The tables with a row that holds <paramref name="value"/>, as text or as bytes.</summary>
    public async Task<List<string>> TablesHoldingAsync(string value, CancellationToken token)
    {
        await using var connection = Connect(ConnectionString);
        await connection.OpenAsync(token);
        var tables = new List<string>();
        await using (var names = await ReadAsync($"""
            SELECT table_name FROM information_schema.tables
            WHERE table_type = 'BASE TABLE' AND table_schema = '{Provider switch { "SqlServer" => "dbo", "MySql" => _name, _ => "public" }}'
            """))
            while (await names.ReadAsync(token)) tables.Add(names.GetString(0));
        var holding = new List<string>();
        foreach (var table in tables)
        {
            await using var rows = await ReadAsync($"SELECT * FROM \"{table}\"");
            var cells = new object[rows.FieldCount];
            while (await rows.ReadAsync(token))
            {
                rows.GetValues(cells);
                if (!cells.Any(Holds)) continue;
                holding.Add(table);
                break;
            }
        }
        return holding;

        Task<DbDataReader> ReadAsync(string sql)
        {
            var command = connection.CreateCommand();
            command.CommandText = sql;
            return command.ExecuteReaderAsync(token);
        }

        bool Holds(object cell) => (cell switch { string text => text, byte[] bytes => Encoding.UTF8.GetString(bytes), _ => "" })
            .Contains(value, StringComparison.Ordinal);
    }

    /// <summary>Ends every connection to this database but the one that does it. New ones are welcome.</summary>
    public async Task CutConnectionsAsync(CancellationToken token)
    {
        await using var connection = Connect(Server);
        await connection.OpenAsync(token);
        var sessions = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = Provider switch
            {
                "SqlServer" => $"SELECT session_id FROM sys.dm_exec_sessions WHERE database_id = DB_ID('{_name}')",
                // By user, because the connection with which EF checks that the database exists names no database.
                "MySql" => $"SELECT id FROM information_schema.processlist WHERE user = '{User}'",
                _ => $"SELECT pid FROM pg_stat_activity WHERE datname = '{_name}'"
            };
            await using var rows = await command.ExecuteReaderAsync(token);
            while (await rows.ReadAsync(token)) sessions.Add($"{rows.GetValue(0)}");
        }
        foreach (var session in sessions)
            try { await ExecuteAsync(Server, Provider == "PostgreSql" ? $"SELECT pg_terminate_backend({session})" : $"KILL {session}", token); }
            catch (DbException) { } // It ended by itself.
    }

    /// <summary>Lets the server know the connections of one process, for <see cref="HasOpenTransactionAsync"/>.</summary>
    public static string NameConnections(string connectionString, string application) =>
        // Connector/NET has no name for its connections, but tells the server its process.
        Provider == "MySql" ? connectionString : $"{connectionString};Application Name={application}";

    /// <summary>Whether a process holds a transaction open.</summary>
    public async Task<bool> HasOpenTransactionAsync(string application, int processId, CancellationToken token)
    {
        await using var connection = Connect(Server);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = Provider switch
        {
            "SqlServer" => $"""
                SELECT count(*) FROM sys.dm_exec_sessions
                WHERE database_id = DB_ID('{_name}') AND program_name = '{application}' AND open_transaction_count > 0
                """,
            // Not innodb_trx: polled more often than every 100 ms, it keeps returning the rows of an earlier read.
            "MySql" => $"""
                SELECT count(*) FROM performance_schema.events_transactions_current open_transaction
                JOIN performance_schema.threads session USING (THREAD_ID)
                JOIN performance_schema.session_connect_attrs client USING (PROCESSLIST_ID)
                WHERE open_transaction.STATE = 'ACTIVE' AND client.ATTR_NAME = '_pid' AND client.ATTR_VALUE = '{processId}'
                """,
            _ => $"SELECT count(*) FROM pg_stat_activity WHERE datname = '{_name}' AND application_name = '{application}' AND xact_start IS NOT NULL"
        };
        return Convert.ToInt64(await command.ExecuteScalarAsync(token)) > 0;
    }

    /// <summary>Lets <paramref name="user"/> read and write existing tables without creating permanent or temporary tables.</summary>
    public Task GrantDataAccessAsync(string user, CancellationToken token) => ExecuteAsync(ConnectionString, $"""
        REVOKE TEMPORARY ON DATABASE "{_name}" FROM PUBLIC;
        REVOKE CREATE ON SCHEMA public FROM PUBLIC;
        GRANT USAGE ON SCHEMA public TO {user};
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {user};
        GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {user};
        """, token);

    public async ValueTask DisposeAsync()
    {
        // Unlike the other servers' commands below, MySQL's leave the connections in the test's pools open,
        // and after enough tests the server refuses new ones.
        if (Provider == "MySql") await CutConnectionsAsync(CancellationToken.None);
        await ExecuteAsync(Server, Provider switch
        {
            "SqlServer" => $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}]",
            "MySql" => $"DROP DATABASE `{_name}`; DROP USER '{User}'",
            _ => $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)"
        }, CancellationToken.None);
    }

    public static async Task ExecuteAsync(string connectionString, string sql, CancellationToken token)
    {
        await using var connection = Connect(connectionString);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }
}
