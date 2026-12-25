using Npgsql;

namespace Elsa.Endurance.Cluster;

/// <summary>A PostgreSQL server in Docker that can be restarted, crash and hang.</summary>
internal sealed class PostgresServer : IAsyncDisposable
{
    private const string Password = "endurance";

    private readonly string _container;
    private readonly string _engineDatabase;

    private PostgresServer(int port, bool sharedDatabase)
    {
        Port = port;
        _container = ContainerName(port);
        _engineDatabase = sharedDatabase ? "elsa" : "engine";

        // The checks connect directly, so a fault between the hosts and the database doesn't touch them.
        Engine = NpgsqlDataSource.Create(EngineConnection(port, "endurance-checks"));
    }

    public int Port { get; }
    public NpgsqlDataSource Engine { get; }

    public static async Task<PostgresServer> StartAsync(string image, bool sharedDatabase)
    {
        var port = FreePort.Find();
        await Command.RunAsync("docker", "run", "--detach", "--name", ContainerName(port), "--publish", $"127.0.0.1:{port}:5432",
            "--env", $"POSTGRES_PASSWORD={Password}", "--env", "POSTGRES_DB=elsa", "--shm-size", "256m",
            image, "-c", "max_connections=400", "-c", "shared_buffers=512MB");
        var server = new PostgresServer(port, sharedDatabase);
        await server.WaitUntilReadyAsync("elsa");
        if (!sharedDatabase) await Command.RunAsync("docker", "exec", server._container, "createdb", "--username", "postgres", server._engineDatabase);
        return server;
    }

    /// <summary>The connection of a host, through the port of its own link.</summary>
    public string ElsaConnection(int port, string application) => Connection(port, "elsa", application);

    /// <inheritdoc cref="ElsaConnection"/>
    public string EngineConnection(int port, string application) => Connection(port, _engineDatabase, application);

    /// <summary>Stops PostgreSQL the way an administrator does, and starts it again.</summary>
    public async Task RestartAsync()
    {
        await Command.RunAsync("docker", "restart", _container);
        await WaitUntilReadyAsync("postgres");
    }

    /// <summary>Kills PostgreSQL. It has to recover from its write-ahead log.</summary>
    public async Task CrashAsync(TimeSpan downtime)
    {
        await Command.RunAsync("docker", "kill", _container);
        await Task.Delay(downtime);
        await Command.RunAsync("docker", "start", _container);
        await WaitUntilReadyAsync("postgres");
    }

    public async Task HangAsync(TimeSpan duration)
    {
        await Command.RunAsync("docker", "pause", _container);
        await Task.Delay(duration);
        await Command.RunAsync("docker", "unpause", _container);
    }

    /// <summary>Ends the connections of every host inside PostgreSQL, as a failover does.</summary>
    public async Task EndSessionsAsync()
    {
        await using var command = Engine.CreateCommand("""
            SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity
            WHERE application_name LIKE 'host-%'
            """);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        await Command.RunAsync("docker", "rm", "--force", "--volumes", _container);
    }

    private static string ContainerName(int port) => $"elsa-endurance-{port}";

    private static string Connection(int port, string database, string application) =>
        $"Host=127.0.0.1;Port={port};Username=postgres;Password={Password};Database={database};Application Name={application}";

    private async Task WaitUntilReadyAsync(string database)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        while (true)
        {
            try
            {
                await using var connection = new NpgsqlConnection(Connection(Port, database, "endurance-ready") + ";Pooling=false;Timeout=2");
                await connection.OpenAsync(limit.Token);
                return;
            }
            catch (NpgsqlException) { await Task.Delay(250, limit.Token); }
        }
    }
}
