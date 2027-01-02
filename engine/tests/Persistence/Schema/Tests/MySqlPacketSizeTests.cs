using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Xunit;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

// A dedicated container keeps changes to the global packet size away from the shared MySQL server.
public sealed class MySqlPacketSizeTests(TestServers servers) : IClassFixture<TestServers>
{
    [SkippableFact]
    public async Task The_engine_requires_room_for_an_escaped_checkpoint_on_first_start_and_reopen()
    {
        var database = await servers.CreateAsync("MySql");
        await EngineMigrations.ApplyAsync(database.Provider, database.ConnectionString, new());

        // MySQL rounds to whole KiB. An open session keeps the limit it acquired on connection.
        const int minimum = 33 * 1024 * 1024;
        await database.ExecuteAsync($"SET GLOBAL max_allowed_packet = {minimum - 1024}");
        await using var belowMinimum = new MySqlConnection(database.ConnectionString);
        await belowMinimum.OpenAsync();
        var refusal = await Assert.ThrowsAsync<StoreFormatException>(() => PrepareAsync(belowMinimum));
        Assert.Contains("max_allowed_packet", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("33 MiB", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("reconnect", refusal.Message, StringComparison.Ordinal);
        Assert.Empty(await database.RowsAsync("SELECT Id FROM elsa_engine_partition LIMIT 1"));

        await database.ExecuteAsync($"SET GLOBAL max_allowed_packet = {minimum}");
        await Assert.ThrowsAsync<StoreFormatException>(() => PrepareAsync(belowMinimum));
        await using var atMinimum = new MySqlConnection(database.ConnectionString);
        await atMinimum.OpenAsync();
        await PrepareAsync(atMinimum);

        await database.ExecuteAsync($"SET GLOBAL max_allowed_packet = {minimum - 1024}");
        await Assert.ThrowsAsync<StoreFormatException>(() => PrepareAsync(atMinimum));

        static Task PrepareAsync(MySqlConnection connection)
        {
            var options = new DbContextOptionsBuilder<EngineDb>().UseMySQL(connection).Options;
            return ServerHosting.PrepareStoreAsync(options, "workflow", MigratedStoreTests.Tenant, default);
        }
    }
}
