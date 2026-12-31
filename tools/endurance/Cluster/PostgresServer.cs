using System.Diagnostics;
using Npgsql;

namespace Elsa.Endurance.Cluster;

/// <summary>A PostgreSQL server in Docker that can be restarted, crash and hang.</summary>
internal sealed class PostgresServer : IAsyncDisposable
{
    private const string Password = "endurance";
    private const string Checks = "endurance-checks";

    private readonly string _container;
    private readonly string _engineDatabase;
    private long _hungUntil;

    private PostgresServer(int port, bool sharedDatabase)
    {
        Port = port;
        _container = ContainerName(port);
        _engineDatabase = sharedDatabase ? "elsa" : "engine";

        // The checks connect directly, so a fault between the hosts and the database doesn't touch them.
        Engine = NpgsqlDataSource.Create(EngineConnection(port, Checks));
        Databases = sharedDatabase ? [Engine] : [Engine, NpgsqlDataSource.Create(ElsaConnection(port, Checks))];
    }

    public int Port { get; }
    public NpgsqlDataSource Engine { get; }

    /// <summary>Every database that the hosts use, <see cref="Engine"/> included.</summary>
    public IReadOnlyList<NpgsqlDataSource> Databases { get; }

    public static async Task<PostgresServer> StartAsync(string image, bool sharedDatabase)
    {
        var port = FreePort.Find();
        await Command.RunAsync("docker", "run", "--detach", "--name", ContainerName(port), "--network", "host", "--env", $"PGPORT={port}",
            "--env", $"POSTGRES_PASSWORD={Password}", "--env", "POSTGRES_DB=elsa", "--shm-size", "256m",
            image, "-c", "listen_addresses=127.0.0.1", "-c", "max_connections=600", "-c", "shared_buffers=512MB");
        var server = new PostgresServer(port, sharedDatabase);
        try
        {
            await server.WaitUntilReadyAsync("elsa");
            if (!sharedDatabase) await Command.RunAsync("docker", "exec", server._container, "createdb", "--username", "postgres", server._engineDatabase);
            return server;
        }
        catch
        {
            await server.DisposeAsync();
            throw;
        }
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
        Volatile.Write(ref _hungUntil, long.MaxValue);
        await Command.RunAsync("docker", "pause", _container);
        await Task.Delay(duration);
        await Command.RunAsync("docker", "unpause", _container);
        Volatile.Write(ref _hungUntil, Environment.TickCount64);
    }

    /// <summary>Whether it was hanging at some time since <paramref name="moment"/>, a value of <see cref="Environment.TickCount64"/>.</summary>
    public bool HungSince(long moment) => Volatile.Read(ref _hungUntil) >= moment;

    /// <summary>Ends the connections of every host inside PostgreSQL, as a failover does.</summary>
    public Task EndSessionsAsync() => Command.RunAsync("docker", "exec", _container, "psql", "--username", "postgres", "--command",
        "SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE application_name LIKE 'host-%'");

    public async ValueTask DisposeAsync()
    {
        foreach (var database in Databases) await database.DisposeAsync();
        await Command.RunAsync("docker", "rm", "--force", "--volumes", _container);
    }

    private static string ContainerName(int port) => $"elsa-endurance-{port}";

    private static string Connection(int port, string database, string application) =>
        $"Host=127.0.0.1;Port={port};Username=postgres;Password={Password};Database={database};Application Name={application};Tcp Keepalive=true;Tcp Keepalive Time=60;Tcp Keepalive Interval=10";

    private async Task WaitUntilReadyAsync(string database)
    {
        var limit = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await using var connection = new NpgsqlConnection(Connection(Port, database, "endurance-ready") + ";Pooling=false;Timeout=2");
                await connection.OpenAsync();
                return;
            }
            catch (NpgsqlException) when (limit.Elapsed < TimeSpan.FromMinutes(5)) { await Task.Delay(250); }
        }
    }
}
