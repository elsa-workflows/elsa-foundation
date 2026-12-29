using System.Data;
using System.Data.Common;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Persistence.EntityFrameworkCore.Migrations.ProviderTests;

/// <summary>Serializable transactions on each server, through the binding that every module uses.</summary>
public sealed class TransactionProviderTests
{
    /// <summary>EF changes the connection string of a SQL Server context, which must not look like another database.</summary>
    [SkippableTheory]
    [InlineData("SqlServer")]
    [InlineData("MySql")]
    [InlineData("PostgreSql")]
    public Task Two_modules_share_a_serializable_transaction(string provider) =>
        ProviderDatabase.RunAsync(provider, async connection =>
        {
            await using var first = new FirstContext(Bind<FirstContext>(provider, connection));
            await using var second = new SecondContext(Bind<SecondContext>(provider, connection));
            await first.Database.ExecuteSqlRawAsync("CREATE TABLE written (id INT PRIMARY KEY)");

            await using (var transaction = await EfSharedTransaction.BeginSerializableAsync([first, second]))
            {
                await transaction.Context<FirstContext>().Database.ExecuteSqlRawAsync("INSERT INTO written VALUES (1)");
                await transaction.Context<SecondContext>().Database.ExecuteSqlRawAsync("INSERT INTO written VALUES (2)");
                await transaction.CommitAsync();
            }

            Assert.Equal(2, await first.Database.ExecuteSqlRawAsync("DELETE FROM written"));

            // The transaction opens its own connection, so it can't follow a context that was pointed at another database.
            foreach (var context in new DbContext[] { first, second })
                context.Database.SetConnectionString(new DbConnectionStringBuilder { ConnectionString = connection, ["Database"] = "another" }.ConnectionString);
            await Assert.ThrowsAsync<EfSharedTransactionTargetMismatchException>(() => EfSharedTransaction.BeginSerializableAsync([first, second]));
        });

    /// <summary>Otherwise the plain reads of the next store lock what they read, and deadlock with its writers.</summary>
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_serializable_transaction_leaves_no_trace_on_a_pooled_SQL_Server_connection(bool asynchronously) =>
        ProviderDatabase.RunAsync("SqlServer", async connection =>
        {
            var options = Bind<FirstContext>("SqlServer", new SqlConnectionStringBuilder(connection) { Pooling = true, MaxPoolSize = 1 }.ConnectionString);
            await using var context = new FirstContext(options);
            if (asynchronously)
                await using (await context.Database.BeginTransactionAsync(IsolationLevel.Serializable))
                    Assert.Equal([4], await ReadIsolationAsync(context));
            else
                using (context.Database.BeginTransaction(IsolationLevel.Serializable))
                    Assert.Equal([4], await ReadIsolationAsync(context));

            await using (var next = new FirstContext(options))
                Assert.Equal([2], await ReadIsolationAsync(next));
            // The database can't be dropped while the pool holds the connection.
            SqlConnection.ClearAllPools();
        });

    private static Task<List<int>> ReadIsolationAsync(DbContext context) => context.Database.SqlQueryRaw<int>(
        "SELECT CAST(transaction_isolation_level AS int) AS [Value] FROM sys.dm_exec_sessions WHERE session_id = @@SPID").ToListAsync();

    private static DbContextOptions<TContext> Bind<TContext>(string provider, string connection) where TContext : DbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.Use(builder, provider, connection, "history");
        return builder.Options;
    }

    public sealed class FirstContext(DbContextOptions<FirstContext> options) : DbContext(options);

    public sealed class SecondContext(DbContextOptions<SecondContext> options) : DbContext(options);
}
