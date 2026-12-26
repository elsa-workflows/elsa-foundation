using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Partitions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using StoredPartition = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

[Collection(nameof(TestServers))]
public sealed class LostHostTests(TestServers servers)
{
    /// <summary>
    /// Otherwise a host that loses power keeps its rows locked until TCP notices, and no other host can take its work over. Its snapshots lock
    /// nothing, but keep the database from cleaning up. SQL Server has no such limit, but its keepalive ends
    /// the connection of a lost host after about 35 seconds.
    /// </summary>
    [SkippableTheory]
    [InlineData("PostgreSql")]
    [InlineData("MySql")]
    public async Task The_database_ends_an_engine_transaction_that_idles_for_a_lease(string provider)
    {
        var database = await servers.CreateAsync(provider);
        await EngineMigrations.ApplyAsync(provider, database.ConnectionString, new());
        var options = StoreOptions.For(provider, database.ConnectionString);
        EngineDb Create() => PostgresPreviewHosting.CreateShippedContext(options, "workflow");
        await using (var db = Create()) await EfStore.PrepareMigratedStoreAsync(db, partitions: 1, default);
        await using var snapshot = await StoreSnapshot.OpenAsync(Create, default);
        await using var lost = await StoreTransaction.OpenAsync(Create, default);
        await HoldAsync(lost);

        await using var successor = await StoreTransaction.OpenAsync(Create, default);
        successor.Engine.Database.SetCommandTimeout(Defaults.Lease * 2);
        await HoldAsync(successor);

        await Assert.ThrowsAnyAsync<Exception>(() => HoldAsync(lost));
        await Assert.ThrowsAnyAsync<Exception>(() => snapshot.Engine.Set<StoredPartition>().CountAsync());
    }

    private static Task HoldAsync(StoreTransaction store) =>
        store.Dialect.Hold<StoredPartition>(store.Engine, "\"Id\" = {0}", 0).AsNoTracking().SingleAsync();
}
