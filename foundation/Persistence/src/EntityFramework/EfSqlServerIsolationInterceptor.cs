using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Elsa.Persistence.EntityFramework;

/// <summary>
/// Gives a SQL Server connection its default isolation level back before it returns to the pool. A connection keeps the level of its last
/// transaction, also for whoever takes it from the pool next (dotnet/SqlClient#96). After a serializable transaction, the plain reads of
/// another store would lock what they read, and deadlock with its writers. It sees only transactions that EF starts, on connections that EF
/// closes.
/// <see cref="EfRelationalProviderBinding"/> adds it to every SQL Server binding. The other databases set the level for one transaction.
/// </summary>
internal sealed class EfSqlServerIsolationInterceptor : DbTransactionInterceptor, IDbConnectionInterceptor
{
    private static readonly EfSqlServerIsolationInterceptor Instance = new();

    private readonly ConditionalWeakTable<DbConnection, object> _changed = new();

    private EfSqlServerIsolationInterceptor()
    {
    }

    /// <summary>Adds the interceptor to <paramref name="builder"/> unless its options already carry it.</summary>
    public static void EnsureAdded(DbContextOptionsBuilder builder)
    {
        if (builder.Options.FindExtension<CoreOptionsExtension>()?.Interceptors?.Contains(Instance) != true)
            builder.AddInterceptors(Instance);
    }

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        if (result.IsolationLevel != IsolationLevel.ReadCommitted) _changed.TryAdd(connection, this);
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
        CancellationToken cancellationToken = default) => new(TransactionStarted(connection, eventData, result));

    InterceptionResult IDbConnectionInterceptor.ConnectionClosing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        if (ResetOf(connection) is { } reset)
            using (reset)
                try { reset.ExecuteNonQuery(); }
                catch (DbException) { } // Usually a lost connection. The work is done, so closing doesn't report it.
        return result;
    }

    async ValueTask<InterceptionResult> IDbConnectionInterceptor.ConnectionClosingAsync(DbConnection connection, ConnectionEventData eventData,
        InterceptionResult result)
    {
        if (ResetOf(connection) is { } reset)
            await using (reset)
                try { await reset.ExecuteNonQueryAsync(); }
                catch (DbException) { } // Usually a lost connection. The work is done, so closing doesn't report it.
        return result;
    }

    private DbCommand? ResetOf(DbConnection connection)
    {
        if (!_changed.Remove(connection) || connection.State != ConnectionState.Open) return null;
        var reset = connection.CreateCommand();
        reset.CommandText = "SET TRANSACTION ISOLATION LEVEL READ COMMITTED";
        return reset;
    }
}
