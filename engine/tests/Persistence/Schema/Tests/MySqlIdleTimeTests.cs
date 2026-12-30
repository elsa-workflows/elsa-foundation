using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MySql.Data.MySqlClient;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

/// <summary>
/// The engine lets MySQL end a session that idles for a lease (<see cref="LostHostTests"/>). MySQL keeps that limit on the session, so the
/// application must not get such a session from its own connection pool.
/// </summary>
[Collection(nameof(TestServers))]
public sealed class MySqlIdleTimeTests(TestServers servers)
{
    private const long Default = 28800;
    private const string ReadLimit = "SELECT CAST(@@SESSION.wait_timeout AS SIGNED) AS `Value`";

    [SkippableFact]
    public async Task The_engine_has_a_connection_pool_of_its_own()
    {
        var connectionString = await CreateAsync();
        var store = (ITransactionSharingEngineStore)new ServerEngineStoreProvider("MySql", (connection, token) =>
                EngineMigrations.ApplyAsync("MySql", connection, new(), cancellationToken: token)).Create(new("node", "workflow", "schedule", null, 1));
        store.UseConnection(connectionString);
        await store.InstallAsync((_, _) => new(true), default);
        await store.PrunePreparedStartsAsync(MigratedStoreTests.Tenant, default);

        await using var application = new MySqlConnection(connectionString);
        await application.OpenAsync();
        await using var command = new MySqlCommand(ReadLimit, application);

        Assert.Equal(Default, Convert.ToInt64(await command.ExecuteScalarAsync()));
    }

    [SkippableFact]
    public async Task A_transaction_of_the_host_keeps_the_limit_until_it_ends()
    {
        var connectionString = await CreateAsync();
        await EngineMigrations.ApplyAsync("MySql", connectionString, new());
        var options = StoreOptions.For("MySql", Elsa.Actors.Persistence.EntityFrameworkCore.Commits.ActorOwners.MySqlOwnerPool(connectionString));
        EngineDb Create() => ServerHosting.CreateContext(options, "workflow");
        await using (var db = Create()) await EfStore.PrepareMigratedStoreAsync(db, partitions: 1, default);
        var host = new DbContextOptionsBuilder();
        EfRelationalProviderBinding.Use(host, "MySql", connectionString, "history");
        await using var context = new DbContext(host.Options);

        await using (var transaction = await context.Database.BeginTransactionAsync())
        {
            await using (await PartitionLock.JoinAsync(Create, transaction.GetDbTransaction())) { }
            // The transaction still holds what the engine locked.
            Assert.Equal(10, await context.Database.SqlQueryRaw<long>(ReadLimit).SingleAsync());
            await transaction.CommitAsync();
        }

        Assert.Equal(Default, await context.Database.SqlQueryRaw<long>(ReadLimit).SingleAsync());
    }

    // With one connection in the pool, a session that the engine gives back is the one that the application gets.
    private async Task<string> CreateAsync() =>
        new MySqlConnectionStringBuilder((await servers.CreateAsync("MySql")).ConnectionString) { Pooling = true, MaximumPoolSize = 1 }.ConnectionString;
}
