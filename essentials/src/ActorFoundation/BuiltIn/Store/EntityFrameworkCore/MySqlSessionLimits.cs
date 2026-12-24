using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace Kernel.EntityFramework;

/// <summary>
/// Keeps the limits the store sets on its MySQL sessions (<see cref="MySqlSessionAbort.IdleLimit"/> and a take's lock timeout)
/// away from an application that uses the same connection string (#6509). Connector/NET hands a pooled session on as it is,
/// so a limited session needs a pool of its own. Where the store cannot open its own session, it puts the limits back.
/// </summary>
internal sealed class MySqlSessionLimits : IAsyncDisposable
{
    private readonly KernelDb _db;
    private readonly string _limits;

    private MySqlSessionLimits(KernelDb db, string limits) => (_db, _limits) = (db, limits);

    /// <summary>
    /// Gives the context a connection of the store's own, from a pool of its own, before it opens one. Connector/NET keeps a
    /// pool per connection string, so one different value separates them; the age of a table cache matters only to
    /// CommandType.TableDirect, which the store never uses. The connection the host configured is not changed. False when the
    /// session may be the application's and its limits have to be put back: the host's connection is already open, or no longer
    /// shows the password a new one needs.
    /// </summary>
    internal static bool UseOwnPool(KernelDb db)
    {
        var connection = (MySqlConnection)db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Closed) return false;
        var settings = new MySqlConnectionStringBuilder(connection.ConnectionString);
        if (string.IsNullOrEmpty(settings.Password)) return false;
        settings.DefaultTableCacheAge++;
        db.Database.SetDbConnection(new MySqlConnection(settings.ConnectionString), contextOwnsConnection: true);
        return true;
    }

    /// <summary>
    /// Opens the connection if it is not, and reads its session's limits before the store changes them. Disposing the result
    /// after the transaction puts them back, and closes the connection if this opened it.
    /// </summary>
    internal static async Task<MySqlSessionLimits> SaveAsync(KernelDb db, CancellationToken cancellationToken)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new MySqlCommand(
                "SELECT CONCAT('SET SESSION wait_timeout = ', @@SESSION.wait_timeout, ', SESSION innodb_lock_wait_timeout = ', @@SESSION.innodb_lock_wait_timeout)",
                (MySqlConnection)db.Database.GetDbConnection());
            return new(db, Convert.ToString(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture)!);
        }
        catch
        {
            await CloseAsync(db);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        var connection = (MySqlConnection)_db.Database.GetDbConnection();
        if (connection.State == ConnectionState.Open)
        {
            try
            {
                // A projection has no owner watchdog. Only the synchronous driver read honours its timeout.
                using var command = new MySqlCommand(_limits, connection) { CommandTimeout = 5 };
                command.ExecuteNonQuery();
            }
            catch (Exception)
            {
                // The transaction has already ended. Keep its outcome, but never lend an unconfirmed session
                // back to the host. Clear only the affected pool before returning this connection to it.
                if (connection.State == ConnectionState.Open)
                {
                    try { MySqlConnection.ClearPool(connection); }
                    catch (Exception)
                    {
                        // A normal Close alone can pool the altered session. Ask this connection to
                        // end its own session before close if Connector/NET could not clear its pool.
                        try
                        {
                            using var discard = new MySqlCommand(
                                FormattableString.Invariant($"KILL CONNECTION {connection.ServerThread}"), connection) { CommandTimeout = 5 };
                            discard.ExecuteNonQuery();
                        }
                        catch (Exception) { } // The server can close the socket before returning an answer.
                    }
                    try { connection.Close(); }
                    catch (Exception) { }
                }
            }
        }
        await CloseAsync(_db);
    }

    /// <summary>
    /// Balances one open: the context does not close a connection it was given. The driver throws when it closes a session it
    /// lost, which must not replace the outcome of the store's call.
    /// </summary>
    internal static async Task CloseAsync(KernelDb db)
    {
        try { await db.Database.CloseConnectionAsync(); }
        catch (Exception) { }
    }
}
