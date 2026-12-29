using Elsa.Foundation.Identity.Tests.OpenIddict.Store;
using Elsa.Foundation.Identity.OpenIddict.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using OpenIddict.Abstractions;
using Xunit;

namespace Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.ProviderTests;

/// <summary>
/// The OpenIddict store on a native database engine, run once per engine below. The scenario that makes the engine matter:
/// access-token validation reads the token's row, so a token one node issued is only valid on another when the nodes share a store.
/// </summary>
public abstract class OpenIddictStoreEngineTests(OpenIddictEngineDatabase engine) : IAsyncLifetime
{
    private const string Section = "CShells:Shells:default:Features:FoundationIdentityOpenIddict";

    private readonly List<ServiceProvider> _nodes = [];
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);

    protected string ConnectionString { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        if (engine.SkipReason is null)
            ConnectionString = await engine.CreateDatabaseAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var node in _nodes)
            await node.DisposeAsync();
    }

    [SkippableFact]
    public async Task Migrates_the_store_and_a_token_one_node_issued_is_found_by_another()
    {
        Skip.If(engine.SkipReason is not null, engine.SkipReason);
        var issuer = await StartNodeAsync();
        var validator = await StartNodeAsync();

        string id;
        await using (var scope = issuer.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>().Database;
            Assert.Equal(1, (await database.GetAppliedMigrationsAsync()).Count());
            Assert.Empty(await database.GetPendingMigrationsAsync());
            id = await OpenIddictStoreTestHost.CreateTokenAsync(scope.ServiceProvider, "issued-on-one-node");
        }

        await using var other = validator.CreateAsyncScope();
        Assert.NotNull(await other.ServiceProvider.GetRequiredService<IOpenIddictTokenManager>().FindByIdAsync(id));
    }

    /// <summary>Nodes that start together all migrate the store, and the engine's own migration lock lets each of them through.</summary>
    [SkippableFact]
    public async Task Nodes_that_start_together_migrate_the_store_once()
    {
        Skip.If(engine.SkipReason is not null, engine.SkipReason);
        var nodes = new[] { Node(), Node(), Node() };

        await Task.WhenAll(nodes.Select(OpenIddictStoreTestHost.StartAsync));

        await using var scope = nodes[0].CreateAsyncScope();
        Assert.Equal(1, (await scope.ServiceProvider.GetRequiredService<OpenIddictIdentityDbContext>().Database.GetAppliedMigrationsAsync()).Count());
    }

    /// <summary>
    /// The store keeps its own schema whatever schema the tool is given for the other modules, because the host looks for its tables
    /// and its migrations history there. The command a host's refusal names must therefore not name a schema.
    /// </summary>
    [SkippableFact]
    public async Task A_host_that_only_validates_starts_on_the_store_the_tool_migrated()
    {
        Skip.If(engine.SkipReason is not null, engine.SkipReason);
        var refusal = await Assert.ThrowsAsync<EfPendingMigrationsException>(() => OpenIddictStoreTestHost.StartAsync(Node(ConnectionString, EfMigratePolicy.Validate)));
        Assert.Contains($"--modules Identity.OpenIddict --provider {engine.Provider} --connection-env", refusal.Message, StringComparison.Ordinal);

        await OpenIddictStoreTestHost.ApplyWithToolAsync(engine.Provider, ConnectionString, schema: "elsa");

        await AssertIssuesTokensAsync(ConnectionString);
    }

    /// <summary>Starts a host that only validates, on <paramref name="connectionString"/>, and issues a token there.</summary>
    protected async Task AssertIssuesTokensAsync(string connectionString)
    {
        var node = Node(connectionString, EfMigratePolicy.Validate);
        await OpenIddictStoreTestHost.StartAsync(node);
        await using var scope = node.CreateAsyncScope();
        await OpenIddictStoreTestHost.CreateTokenAsync(scope.ServiceProvider, "validated-user");
    }

    [SkippableFact]
    public async Task A_prune_removes_expired_and_redeemed_entries_and_keeps_the_rest()
    {
        Skip.If(engine.SkipReason is not null, engine.SkipReason);
        var node = await StartNodeAsync();
        var scenario = new OpenIddictPruneScenario(node, _time);
        var entries = await scenario.SeedAsync(extraExpired: 20);

        await node.GetServices<IHostedService>().OfType<OpenIddictTokenPruner>().Single().PruneAsync(CancellationToken.None);

        Assert.Equal(entries.Kept, await scenario.RemainingAsync(entries.All));
    }

    private async Task<ServiceProvider> StartNodeAsync()
    {
        var node = Node();
        await OpenIddictStoreTestHost.StartAsync(node);
        return node;
    }

    /// <summary>A node of the deployment: the store on the engine's database, as the default shell's settings name it, and the prune beside it.</summary>
    private ServiceProvider Node() => Node(ConnectionString, EfMigratePolicy.AutoMigrate);

    private ServiceProvider Node(string connectionString, EfMigratePolicy policy)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [$"{Section}:IsDevelopmentOrDemo"] = "false",
                [$"{Section}:Provider"] = engine.Provider,
                [$"{Section}:ConnectionString"] = connectionString,
                [$"{EfMigrateOptions.SectionName}:{nameof(EfMigrateOptions.Policy)}"] = policy.ToString()
            })
            .Build();
        var node = OpenIddictStoreTestHost.CreateProvider(configuration, services =>
        {
            services.AddSingleton<TimeProvider>(_time);
            services.AddOpenIddictPruning(configuration);
        });
        _nodes.Add(node);
        return node;
    }
}

[Collection(PostgreSqlOpenIddictDatabase.Collection)]
public sealed class PostgreSqlOpenIddictStoreEngineTests(PostgreSqlOpenIddictDatabase engine) : OpenIddictStoreEngineTests(engine)
{
    private readonly PostgreSqlOpenIddictDatabase _engine = engine;

    /// <summary>
    /// The host's account can then be one that reads and writes rows and creates nothing, while the pipeline that migrates has
    /// another.
    /// </summary>
    [SkippableFact]
    public async Task A_host_that_only_validates_needs_no_right_to_create_tables()
    {
        Skip.If(_engine.SkipReason is not null, _engine.SkipReason);
        await OpenIddictStoreTestHost.ApplyWithToolAsync(_engine.Provider, ConnectionString);
        var password = Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand(
                $"""
                CREATE ROLE rows_only LOGIN PASSWORD '{password}';
                GRANT USAGE ON SCHEMA "Identity" TO rows_only;
                GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA "Identity" TO rows_only;
                """, connection);
            await command.ExecuteNonQueryAsync();
        }

        var rowsOnly = new NpgsqlConnectionStringBuilder(ConnectionString) { Username = "rows_only", Password = password }.ConnectionString;
        await using (var connection = new NpgsqlConnection(rowsOnly))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("""CREATE TABLE "Identity".refused (id integer)""", connection);
            var refusal = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
        }

        await AssertIssuesTokensAsync(rowsOnly);
    }
}

[Collection(SqlServerOpenIddictDatabase.Collection)]
public sealed class SqlServerOpenIddictStoreEngineTests(SqlServerOpenIddictDatabase engine) : OpenIddictStoreEngineTests(engine);
