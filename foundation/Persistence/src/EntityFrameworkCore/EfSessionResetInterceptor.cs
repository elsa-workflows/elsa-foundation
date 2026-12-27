using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Undoes what a transaction changed on its session, before the connection returns to the pool. MySQL keeps every changed setting for whoever
/// takes the connection next, SQL Server only the isolation level. It sees only connections that EF closes.
/// <see cref="EfRelationalProviderBinding"/> adds it to every binding of those databases. PostgreSQL can change a setting for one transaction.
/// </summary>
/// <remarks>
/// On SQL Server, a connection keeps the isolation level of its last transaction (dotnet/SqlClient#96). After a serializable transaction, the
/// plain reads of another store would lock what they read, and deadlock with its writers. The interceptor sets the default level again
/// after every transaction with another level that EF starts.
/// </remarks>
public sealed class EfSessionResetInterceptor : DbTransactionInterceptor, IDbConnectionInterceptor
{
    private static readonly EfSessionResetInterceptor Instance = new();

    private readonly ConditionalWeakTable<DbConnection, string> _resets = new();

    private EfSessionResetInterceptor()
    {
    }

    /// <summary>Adds the interceptor to <paramref name="builder"/> unless its options already carry it.</summary>
    internal static void EnsureAdded(DbContextOptionsBuilder builder)
    {
        if (builder.Options.FindExtension<CoreOptionsExtension>()?.Interceptors?.Contains(Instance) != true)
            builder.AddInterceptors(Instance);
    }

    /// <summary>Runs <paramref name="sql"/> on <paramref name="connection"/> when the context that opened it closes it. A later call replaces it.</summary>
    public static void ResetOnClose(DbConnection connection, string sql) => Instance._resets.AddOrUpdate(connection, sql);

    public override DbTransaction TransactionStarted(DbConnection connection, TransactionEndEventData eventData, DbTransaction result)
    {
        if (result.IsolationLevel != IsolationLevel.ReadCommitted && eventData.Context?.Database.ProviderName == EfProviderNames.SqlServer)
            ResetOnClose(connection, "SET TRANSACTION ISOLATION LEVEL READ COMMITTED");
        return result;
    }

    public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
        CancellationToken cancellationToken = default) => new(TransactionStarted(connection, eventData, result));

    InterceptionResult IDbConnectionInterceptor.ConnectionClosing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        using var reset = TakeReset(connection);
        try { reset?.ExecuteNonQuery(); }
        catch { } // Usually a lost connection. The work is done, so closing must not make it look failed.
        return result;
    }

    async ValueTask<InterceptionResult> IDbConnectionInterceptor.ConnectionClosingAsync(DbConnection connection, ConnectionEventData eventData,
        InterceptionResult result)
    {
        // Connector/NET has a time limit only for a synchronous call, and a server that does not answer must not hold the caller.
        if (eventData.Context?.Database.ProviderName == EfProviderNames.MySql)
            return ((IDbConnectionInterceptor)this).ConnectionClosing(connection, eventData, result);
        await using var reset = TakeReset(connection);
        try { if (reset is not null) await reset.ExecuteNonQueryAsync(); }
        catch { } // As in ConnectionClosing.
        return result;
    }

    private DbCommand? TakeReset(DbConnection connection)
    {
        if (!_resets.TryGetValue(connection, out var sql)) return null;
        _resets.Remove(connection);
        if (connection.State != ConnectionState.Open) return null;
        var reset = connection.CreateCommand();
        (reset.CommandText, reset.CommandTimeout) = (sql, 5);
        return reset;
    }
}
