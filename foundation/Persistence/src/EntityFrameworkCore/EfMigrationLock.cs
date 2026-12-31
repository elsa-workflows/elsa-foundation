using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// <c>Database.MigrateAsync</c> for several hosts at once. EF takes a migration lock of its own, which is enough on SQL Server and
/// MySQL. On SQLite a killed process leaves it behind (<see cref="EfSqliteMigrationLock"/>), and on PostgreSQL it does not cover a
/// whole batch, so this holds another one there.
/// </summary>
/// <remarks>
/// EF's PostgreSQL lock is a <c>LOCK TABLE</c> on the migrations history, which ends with its transaction. EF commits after every
/// migration and locks again for the next, but reads which migrations are applied only once, at the start. With two or more pending,
/// a second host gets in between two of them and both then apply the rest, so one fails on a table that exists already.
/// <para>
/// The lock here is a PostgreSQL advisory lock in a transaction on a connection of its own, one per database. It is not a session
/// lock, because a pooler in transaction mode (PgBouncer) can hand the unlock to another session and leave the lock held for ever. It
/// ends with its transaction, so a killed process leaves nothing behind.
/// </para>
/// </remarks>
public static class EfMigrationLock
{
    // "ElsaMigr" in ASCII. Advisory locks share one number space per database.
    private const string TryLockSql = "SELECT pg_catalog.pg_try_advisory_xact_lock(x'456c73614d696772'::bigint)";

    // Polled rather than waited for in the database: a waiting statement keeps a snapshot open, which CREATE INDEX CONCURRENTLY in the
    // holder's migration would wait for in turn, and it would end at the command timeout.
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Applies <paramref name="context"/>'s pending migrations as <c>Database.MigrateAsync</c> does, after waiting for any other host
    /// that is migrating the same database. On SQLite it takes no lock when nothing is pending.
    /// </summary>
    /// <param name="options">The host's migrate options; <see cref="EfMigrateOptions.SqliteMigrationLockStaleAfter"/> is how long a held SQLite lock is waited for before it is reported.</param>
    /// <exception cref="EfMigrationLockStaleException">Migrations are pending and the SQLite lock has been held longer than the bound.</exception>
    public static async Task MigrateAsync(DbContext context, EfMigrateOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (EfSqliteMigrationLock.IsSqlite(context) && !(await context.Database.GetPendingMigrationsAsync(cancellationToken)).Any())
            return;
        await RunAsync(context, options, context.Database.MigrateAsync, cancellationToken);
    }

    /// <summary>Runs <paramref name="migrate"/> once no other host is migrating <paramref name="context"/>'s database.</summary>
    internal static async Task RunAsync(DbContext context, EfMigrateOptions options, Func<CancellationToken, Task> migrate, CancellationToken cancellationToken)
    {
        if (!string.Equals(context.Database.ProviderName, EfProviderNames.PostgreSql, StringComparison.Ordinal))
        {
            await EfSqliteMigrationLock.AwaitReleasedAsync(context, options, cancellationToken);
            await migrate(cancellationToken);
            return;
        }

        await EnsurePostgresDatabaseAsync(context.GetService<IRelationalDatabaseCreator>(), cancellationToken);
        await using var connection = (DbConnection)((ICloneable)context.Database.GetDbConnection()).Clone();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // The transaction is idle while the migrations run, however long that takes, and losing it loses the lock.
        command.CommandText = "SET LOCAL idle_in_transaction_session_timeout = 0";
        await command.ExecuteNonQueryAsync(cancellationToken);
        command.CommandText = TryLockSql;
        while (await command.ExecuteScalarAsync(cancellationToken) is not true)
            await Task.Delay(PollInterval, cancellationToken);
        await migrate(cancellationToken);
    }

    /// <summary>Creates the database as EF would have, because the lock lives in it, and lets one host win when several do.</summary>
    private static async Task EnsurePostgresDatabaseAsync(IRelationalDatabaseCreator database, CancellationToken cancellationToken)
    {
        if (await database.ExistsAsync(cancellationToken))
            return;
        try
        {
            await database.CreateAsync(cancellationToken);
        }
        catch (DbException)
        {
            if (!await database.ExistsAsync(cancellationToken))
                throw;
        }
    }
}
