using DotNet.Testcontainers.Builders;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.SharedResources.Tests;

/// <summary>Disposable PostgreSQL databases for the Runtime resource, diagnostics, and dedicated engine store.</summary>
public sealed class PostgreSqlTargetFixture : IAsyncLifetime
{
    public const string CollectionName = "shared-persistence-postgresql";
    public const string SyntheticPassword = "elsa-shared-persistence-canary";
    private static readonly bool RequirePostgreSql =
        Environment.GetEnvironmentVariable("ELSA_SHARED_PERSISTENCE_REQUIRE_POSTGRESQL") is "1" or "true";

    private PostgreSqlContainer? _container;

    public bool IsAvailable { get; private set; }
    public string? SkipReason { get; private set; }
    public string PrimaryConnectionString { get; private set; } = null!;
    public string DiagnosticsConnectionString { get; private set; } = null!;
    public string EngineConnectionString { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder("postgres:16-alpine")
                .WithDatabase("elsa_fixture")
                .WithUsername("postgres")
                .WithPassword(SyntheticPassword)
                .Build();
            await _container.StartAsync();
        }
        catch (Exception exception) when (!RequirePostgreSql && IsDockerUnavailable(exception))
        {
            SkipReason = $"Docker/PostgreSQL unavailable: {exception.Message}";
            return;
        }

        var adminConnection = _container.GetConnectionString();
        PrimaryConnectionString = await CreateDatabaseAsync(adminConnection, "primary");
        DiagnosticsConnectionString = await CreateDatabaseAsync(adminConnection, "diagnostics");
        EngineConnectionString = await CreateDatabaseAsync(adminConnection, "engine");
        IsAvailable = true;
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    /// <summary>Allocates independent databases for a reload journey without changing the collection's baseline targets.</summary>
    public async Task<(string First, string Second)> CreateIsolatedTargetsAsync()
    {
        if (!IsAvailable || _container is null)
            throw new InvalidOperationException("PostgreSQL is not available for this fixture.");
        var admin = _container.GetConnectionString();
        return (await CreateDatabaseAsync(admin, "reload_first"),
            await CreateDatabaseAsync(admin, "reload_second"));
    }

    private static async Task<string> CreateDatabaseAsync(string adminConnection, string role)
    {
        var name = $"elsa_{role}_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE \"{name}\"";
        await command.ExecuteNonQueryAsync();
        return new NpgsqlConnectionStringBuilder(adminConnection) { Database = name }.ConnectionString;
    }

    private static bool IsDockerUnavailable(Exception exception) =>
        exception is DockerUnavailableException ||
        exception.GetType().Name.Contains("Docker", StringComparison.OrdinalIgnoreCase) ||
        exception.InnerException is not null && IsDockerUnavailable(exception.InnerException);
}

[CollectionDefinition(PostgreSqlTargetFixture.CollectionName)]
public sealed class PostgreSqlTargetCollection : ICollectionFixture<PostgreSqlTargetFixture>
{
}
