using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using MySql.Data.MySqlClient;
using Npgsql;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>What a database says about the sessions in it, and the ways to hold or end one from outside.</summary>
internal sealed class DatabaseSessions(string engine, Func<EngineDb> admin)
{
    /// <summary>How <see cref="Describe"/> writes the error of a deadlock's victim.</summary>
    public string Deadlock => engine switch { "postgresql" => "pg 40P01", "sqlserver" => "mssql 1205", _ => "mysql 1213" };

    /// <summary>The failure of a store call with the database's own error code.</summary>
    public static string Describe(Exception error)
    {
        var kind = error is StoreException store ? store.Failure + " " : "";
        for (var inner = error; inner is not null; inner = inner.InnerException)
            switch (inner)
            {
                case PostgresException postgres: return kind + "pg " + postgres.SqlState;
                case SqlException sql: return kind + "mssql " + sql.Number;
                case MySqlException mysql: return kind + "mysql " + mysql.Number;
                case SqliteException sqlite: return kind + "sqlite " + sqlite.SqliteErrorCode;
            }
        return kind + error.GetBaseException().GetType().Name;
    }

    /// <summary>Another transaction runs this statement and holds its locks until disposed. Then it is rolled back.</summary>
    public async Task<IAsyncDisposable> HoldAsync(string sql)
    {
        var db = admin();
        var transaction = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync(Quote(sql));
        return new Hold(db, transaction);
    }

    /// <summary>Waits until <paramref name="count"/> sessions wait for a lock. False when <paramref name="attempt"/> ended first, or after 10 seconds.</summary>
    public async Task<bool> WaitAsync(int count, Task? attempt = null)
    {
        await using var db = admin();
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < TimeSpan.FromSeconds(10) && attempt is not { IsCompleted: true }; await Task.Delay(20))
            if (await CountAsync(db, Waiting) >= count) return true;
        return false;
    }

    /// <summary>The database's own count of deadlocks so far. PostgreSQL's lags behind the error that the victim gets.</summary>
    public async Task<long> CountDeadlocksAsync()
    {
        await using var db = admin();
        return await CountAsync(db, engine switch
        {
            "postgresql" => "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()",
            "sqlserver" => "SELECT cntr_value FROM sys.dm_os_performance_counters WHERE counter_name = 'Number of Deadlocks/sec' AND instance_name = '_Total'",
            _ => "SELECT `COUNT` FROM information_schema.INNODB_METRICS WHERE NAME = 'lock_deadlocks'"
        });
    }

    /// <summary>Ends one busy session of the store, whatever it is doing. Returns how many ended.</summary>
    public async Task<int> KillWorkerAsync()
    {
        await using var db = admin();
        var session = await ReadAsync(db, engine switch
        {
            "postgresql" => "SELECT pid FROM pg_stat_activity WHERE application_name = 'engine-worker' AND datname = current_database() AND state <> 'idle' ORDER BY random() LIMIT 1",
            "sqlserver" => "SELECT TOP 1 session_id FROM sys.dm_exec_sessions WHERE program_name = 'engine-worker' AND database_id = DB_ID() AND (open_transaction_count > 0 OR status = 'running') ORDER BY NEWID()",
            _ => "SELECT ID FROM information_schema.PROCESSLIST WHERE DB = DATABASE() AND ID <> CONNECTION_ID() AND (COMMAND <> 'Sleep' OR ID IN (SELECT trx_mysql_thread_id FROM information_schema.INNODB_TRX)) ORDER BY RAND() LIMIT 1"
        });
        if (session is null) return 0;
        await ReadAsync(db, engine switch
        {
            "postgresql" => $"SELECT pg_terminate_backend({session})",
            "sqlserver" => $"KILL {session}",
            _ => $"KILL CONNECTION {session}"
        });
        return 1;
    }

    /// <summary>The first value that the statement returns.</summary>
    public static async Task<string?> ReadAsync(DbContext db, string sql, CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken)) is { Length: > 0 } text ? text : null;
    }

    private static async Task<long> CountAsync(DbContext db, string sql) => long.TryParse(await ReadAsync(db, sql), out var count) ? count : 0;

    // Every case has its own database, so every session that waits in it belongs to the case.
    private string Waiting => engine switch
    {
        "postgresql" => "SELECT COUNT(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
        "sqlserver" => "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND database_id = DB_ID()",
        _ => """
            SELECT COUNT(DISTINCT w.REQUESTING_THREAD_ID) FROM performance_schema.data_lock_waits w
            JOIN performance_schema.data_locks l ON l.ENGINE = w.ENGINE AND l.ENGINE_LOCK_ID = w.REQUESTING_ENGINE_LOCK_ID
            WHERE l.OBJECT_SCHEMA = DATABASE()
            """
    };

    private string Quote(string sql) => engine == "mysql" ? sql.Replace('"', '`') : sql;

    private sealed class Hold(DbContext db, IDbContextTransaction transaction) : IAsyncDisposable
    {
        private bool _ended;

        public async ValueTask DisposeAsync()
        {
            if (_ended) return;
            _ended = true;
            await transaction.RollbackAsync();
            await db.DisposeAsync();
        }
    }
}
