using System.Diagnostics;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.ProviderTests;

/// <summary>A command that waits for another transaction ends as soon as the caller cancels it, whatever the driver does itself.</summary>
public sealed class ServerCommandProviderTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(1);

    [SkippableTheory]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    [InlineData("PostgreSql")]
    public Task A_cancelled_command_ends_at_once_and_leaves_the_connection_usable(string provider) =>
        ProviderDatabase.RunAsync(provider, async connection =>
        {
            await using var holder = Open(provider, connection);
            await holder.Database.ExecuteSqlRawAsync("CREATE TABLE held (id INT PRIMARY KEY, value INT NOT NULL)");
            await holder.Database.ExecuteSqlRawAsync("INSERT INTO held VALUES (1, 0)");
            await using var hold = await holder.Database.BeginTransactionAsync();
            await holder.Database.ExecuteSqlRawAsync("UPDATE held SET value = 1 WHERE id = 1");

            await using var waiter = Open(provider, connection);
            await waiter.Database.OpenConnectionAsync();
            await AssertCancelledAsync(token => waiter.Database.ExecuteSqlRawAsync("UPDATE held SET value = 2 WHERE id = 1", token));
            await AssertCancelledAsync(token => waiter.Database.SqlQueryRaw<int>(LockingRead(provider)).ToListAsync(token));

            Assert.Equal([7], await waiter.Database.SqlQueryRaw<int>(Named(provider, "SELECT 7")).ToListAsync());
        });

    private static async Task AssertCancelledAsync(Func<CancellationToken, Task> command)
    {
        using var cancelled = new CancellationTokenSource(Wait);
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command(cancelled.Token));
        // Without the cancellation, the command waits for the lock for 30 seconds or longer.
        Assert.InRange(watch.Elapsed, Wait - TimeSpan.FromMilliseconds(100), Wait + TimeSpan.FromSeconds(10));
    }

    private static string LockingRead(string provider) => provider == "SqlServer"
        ? "SELECT value AS [Value] FROM held WITH (UPDLOCK) WHERE id = 1"
        : Named(provider, "SELECT value") + " FROM held WHERE id = 1 FOR UPDATE";

    private static string Named(string provider, string select) => select + (provider == "MySql" ? " AS `Value`" : " AS \"Value\"");

    private static DbContext Open(string provider, string connection)
    {
        var builder = new DbContextOptionsBuilder();
        EfRelationalProviderBinding.Use(builder, provider, connection, "history");
        return new DbContext(builder.Options);
    }
}
