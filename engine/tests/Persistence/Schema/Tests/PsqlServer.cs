using System.Text;
using DotNet.Testcontainers.Containers;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>One PostgreSQL server for a test class, reached with its own <c>psql</c> and <c>pg_dump</c>.</summary>
public sealed class PsqlServer : IAsyncLifetime
{
    private PostgreSqlContainer? container;
    private string? unavailable;
    private int databases;

    public async Task InitializeAsync()
    {
        try
        {
            container = new PostgreSqlBuilder("postgres:17-alpine").Build();
            await container.StartAsync();
        }
        catch (Exception exception) when (Environment.GetEnvironmentVariable("ELSA_ACTOR_FOUNDATION_REQUIRE_DATABASES") is not ("1" or "true"))
        {
            // A fixture cannot skip a test, so the first call does.
            unavailable = $"PostgreSQL unavailable: {exception.Message}";
        }
    }

    public async Task DisposeAsync()
    {
        if (container is not null) await container.DisposeAsync();
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"script_{Interlocked.Increment(ref databases)}";
        Assert.Equal((0, ""), await RunAsync("postgres", $"CREATE DATABASE {name};"));
        return name;
    }

    /// <summary>Runs <paramref name="script"/> from a file. Only errors are returned: notices are switched off.</summary>
    public async Task<(long ExitCode, string Error)> RunAsync(string database, string script, bool stopOnError = true)
    {
        var path = $"/tmp/{Guid.NewGuid():N}.sql";
        await Server.CopyAsync(Encoding.UTF8.GetBytes(script), path);
        var result = await Server.ExecAsync(["env", "PGOPTIONS=-c client_min_messages=warning", "psql", "-X", "-q", "-U", "postgres",
            "-d", database, .. stopOnError ? ["-v", "ON_ERROR_STOP=1"] : Array.Empty<string>(), "-f", path]);
        return (result.ExitCode ?? -1, result.Stderr);
    }

    /// <summary>The whole database as SQL: tables, indexes and rows.</summary>
    public async Task<string> DumpAsync(string database)
    {
        var result = await Server.ExecAsync(["pg_dump", "-U", "postgres", database]);
        Assert.True(result.ExitCode == 0, result.Stderr);
        // These two lines carry a random key.
        return string.Join('\n', result.Stdout.Split('\n').Where(line => !line.StartsWith("\\restrict", StringComparison.Ordinal) &&
            !line.StartsWith("\\unrestrict", StringComparison.Ordinal)));
    }

    private PostgreSqlContainer Server
    {
        get
        {
            Skip.If(unavailable is not null, unavailable);
            return container!;
        }
    }
}
