using Npgsql;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>One empty PostgreSQL database for one test, dropped when the test ends.</summary>
internal sealed class PostgresTestDatabase : IAsyncDisposable
{
    private const string ServerVariable = "KERNEL_HOST_TEST_POSTGRES";
    private readonly string _name;

    private PostgresTestDatabase(string name) => _name = name;

    /// <summary>The configured connection. It may create and drop databases.</summary>
    public static string Server => Environment.GetEnvironmentVariable(ServerVariable) is { Length: > 0 } server
        ? server
        : throw new InvalidOperationException($"{ServerVariable} is not set.");

    public string ConnectionString => new NpgsqlConnectionStringBuilder(Server) { Database = _name }.ToString();

    /// <summary>Skips the calling test when no PostgreSQL server is configured.</summary>
    public static void RequireServer() => Skip.If(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ServerVariable)),
        $"Requires {ServerVariable}: a PostgreSQL connection that may create and drop databases.");

    public static async Task<PostgresTestDatabase> CreateAsync(string prefix, CancellationToken token)
    {
        var name = $"{prefix}_{Guid.NewGuid():N}";
        await ExecuteAsync(Server, $"CREATE DATABASE \"{name}\"", token);
        return new(name);
    }

    /// <summary>Drops every connection and refuses new ones, as a server that restarts does.</summary>
    public Task CloseAsync(CancellationToken token) => ExecuteAsync(Server, $"""
        ALTER DATABASE "{_name}" WITH ALLOW_CONNECTIONS false;
        SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{_name}';
        """, token);

    public Task OpenAsync(CancellationToken token) => ExecuteAsync(Server, $"ALTER DATABASE \"{_name}\" WITH ALLOW_CONNECTIONS true", token);

    /// <summary>Lets <paramref name="user"/> read and write the tables that exist now, but not change the schema.</summary>
    public Task GrantDataAccessAsync(string user, CancellationToken token) => ExecuteAsync(ConnectionString, $"""
        REVOKE CREATE ON SCHEMA public FROM PUBLIC;
        GRANT USAGE ON SCHEMA public TO {user};
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {user};
        GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO {user};
        """, token);

    public async ValueTask DisposeAsync() =>
        await ExecuteAsync(Server, $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)", CancellationToken.None);

    public static async Task ExecuteAsync(string connectionString, string sql, CancellationToken token)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }
}
