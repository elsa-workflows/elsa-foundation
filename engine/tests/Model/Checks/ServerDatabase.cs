using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using MySql.Data.MySqlClient;
using Npgsql;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// The server database that a check runs on. ENGINE_PREVIEW_DATABASE names it: PostgreSql (the default), SqlServer or MySql.
/// </summary>
internal static class ServerDatabase
{
    private static readonly string Name = Environment.GetEnvironmentVariable("ENGINE_PREVIEW_DATABASE") is { Length: > 0 } name ? name : "PostgreSql";

    /// <summary>The empty database of this check. For the commands that create and drop databases it names only the server.</summary>
    internal static string Connection => Environment.GetEnvironmentVariable("ENGINE_PREVIEW_SERVER")
        ?? throw new InvalidOperationException("Set ENGINE_PREVIEW_SERVER to an empty database that only this check uses.");

    /// <summary>The type of a column that can be compared with a key of the store.</summary>
    internal static string KeyType => Name switch
    {
        "SqlServer" => $"nvarchar(200) COLLATE {EfOrdinalCollation.SqlServer}",
        "MySql" => $"varchar(200) COLLATE {EfOrdinalCollation.MySql}",
        _ => "text"
    };

    /// <summary>Whether the time that the store reads has more digits than milliseconds.</summary>
    internal static bool KeepsMicroseconds => Name != "MySql";

    /// <summary>The statement <paramref name="sql"/> of the store, with <paramref name="time"/> in UTC as the time of the database.</summary>
    internal static string StopClock(string sql, string time) => Name switch
    {
        "SqlServer" => sql.Replace("SYSUTCDATETIME()", $"CAST('{time}' AS datetime2)", StringComparison.Ordinal),
        "MySql" => sql.Replace("SYSDATE(3)", $"TIMESTAMP '{time}'", StringComparison.Ordinal),
        _ => sql.Replace("clock_timestamp()", $"timestamptz '{time}+00'", StringComparison.Ordinal)
    };

    internal static bool IsPostgreSql => Name == "PostgreSql";
    internal static bool IsMySql => Name == "MySql";

    internal static DbContextOptionsBuilder<TContext> UseServer<TContext>(this DbContextOptionsBuilder<TContext> options, string connection)
        where TContext : DbContext
    {
        UseServer((DbContextOptionsBuilder)options, connection);
        return options;
    }

    internal static DbContextOptionsBuilder UseServer(this DbContextOptionsBuilder options, string connection)
    {
        EfRelationalProviderBinding.Use(options, Name, connection, HistoryRepository.DefaultTableName);
        return IsPostgreSql ? options : options.AddInterceptors(new ServerSql(sqlServer: Name == "SqlServer"));
    }

    /// <summary>Creates a database for a check on the server that ENGINE_PREVIEW_SERVER names.</summary>
    internal static void Create(string name)
    {
        using var server = OpenServer();
        Create(server, name);
    }

    internal static void Drop(string name)
    {
        using var server = OpenServer();
        server.Database.ExecuteSqlRaw(Name switch
        {
            "SqlServer" => $"ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]",
            "MySql" => $"DROP DATABASE `{name}`",
            _ => $"DROP DATABASE \"{name}\" WITH (FORCE)"
        });
    }

    private static void Create(DbContext server, string name) => server.Database.ExecuteSqlRaw(Name switch
    {
        // The engine refuses a database without these two options.
        "SqlServer" => $"""
            CREATE DATABASE [{name}];
            ALTER DATABASE [{name}] SET READ_COMMITTED_SNAPSHOT ON;
            ALTER DATABASE [{name}] SET ALLOW_SNAPSHOT_ISOLATION ON;
            """,
        "MySql" => $"CREATE DATABASE `{name}`",
        _ => $"CREATE DATABASE \"{name}\""
    });

    private static DbContext OpenServer() => Open(Connection);

    private static DbContext Open(string connection) => new(new DbContextOptionsBuilder().UseServer(connection).Options);

    /// <summary>
    /// A connection for a scenario that needs an empty store of its own: another schema on PostgreSQL, another database elsewhere.
    /// </summary>
    internal static string Separate(string connection, string name)
    {
        using var context = Open(connection);
        var database = $"{context.Database.GetDbConnection().Database}_{name}";
        if (IsPostgreSql) context.Database.ExecuteSqlRaw($"CREATE SCHEMA {name}");
        else Create(context, database);
        return IsPostgreSql ? new NpgsqlConnectionStringBuilder(connection) { SearchPath = name }.ConnectionString
            : new DbConnectionStringBuilder { ConnectionString = connection, ["Database"] = database }.ConnectionString;
    }

    /// <summary>The same database, through a pool that holds one connection.</summary>
    internal static string WithOneConnection(string connection) => Name switch
    {
        "SqlServer" => new SqlConnectionStringBuilder(connection) { MaxPoolSize = 1, ConnectTimeout = 3 }.ConnectionString,
        "MySql" => new MySqlConnectionStringBuilder(connection) { MaximumPoolSize = 1, ConnectionTimeout = 3 }.ConnectionString,
        _ => new NpgsqlConnectionStringBuilder(connection) { MaxPoolSize = 1, Timeout = 3 }.ConnectionString
    };

    internal static Task MigrateAsync(string connection, EfMigrateOptions options, CancellationToken token) =>
        EngineMigrations.ApplyAsync(Name, connection, options, cancellationToken: token);

    /// <summary>Whether the check has the database to itself.</summary>
    internal static Task<bool> IsEmptyAsync(EngineDb database, CancellationToken cancellationToken) => Name switch
    {
        "SqlServer" => database.Database.SqlQueryRaw<bool>(
            "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.tables) THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync(cancellationToken),
        "MySql" => database.Database.SqlQueryRaw<bool>(
            "SELECT NOT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = DATABASE()) AS `Value`").SingleAsync(cancellationToken),
        // Objects in a later search-path schema can be resolved by unqualified fixture SQL.
        _ => database.Database.SqlQueryRaw<bool>("""
            WITH user_schema AS (
                SELECT oid, nspname FROM pg_catalog.pg_namespace
                WHERE nspname <> 'information_schema' AND nspname !~ '^pg_'
            )
            SELECT EXISTS (SELECT 1 FROM user_schema WHERE nspname = pg_catalog.current_schema()) AND NOT EXISTS (
                SELECT 1 FROM pg_catalog.pg_depend dependency
                JOIN user_schema ns ON ns.oid = dependency.refobjid
                WHERE dependency.refclassid = 'pg_catalog.pg_namespace'::pg_catalog.regclass
            ) AS "Value"
            """).SingleAsync(cancellationToken)
    };

    /// <summary>
    /// What a migration that changes the store's format does first: it waits for the operations that hold the format, and keeps new ones out.
    /// </summary>
    internal static Task HoldFormatAsync(EngineDb db, CancellationToken token) => db.Database.ExecuteSqlRawAsync(IsPostgreSql
        ? """
            SELECT pg_advisory_xact_lock(48602346, ('"elsa_engine_store_version"'::regclass::oid::bigint - 2147483648)::integer);
            SELECT 1 FROM "elsa_engine_store_version" FOR UPDATE;
            """
        : """UPDATE "elsa_engine_store_version" SET "StoreSchema" = "StoreSchema" """, token);

    /// <summary>The number by which the server knows an open connection.</summary>
    internal static int SessionId(DbConnection connection) => connection switch
    {
        SqlConnection sqlServer => sqlServer.ServerProcessId,
        MySqlConnection mySql => mySql.ServerThread,
        _ => ((NpgsqlConnection)connection).ProcessID
    };

    /// <summary>Whether a session waits for a lock of <paramref name="blocker"/>, or of any session when that is null.</summary>
    internal static Task<bool> HasWaitingSessionAsync(EngineDb database, CancellationToken token, int? blocker = null) =>
        database.Database.SqlQueryRaw<bool>(Name switch
        {
            "SqlServer" => """
                SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.dm_exec_requests
                    WHERE database_id = DB_ID() AND blocking_session_id > 0 AND blocking_session_id = coalesce({0}, blocking_session_id))
                    THEN 1 ELSE 0 END AS bit) AS [Value]
                """,
            "MySql" => """
                SELECT EXISTS (SELECT 1 FROM performance_schema.data_lock_waits AS waits
                    JOIN performance_schema.threads AS blocker ON blocker.THREAD_ID = waits.BLOCKING_THREAD_ID
                    WHERE blocker.PROCESSLIST_DB = DATABASE() AND blocker.PROCESSLIST_ID = coalesce({0}, blocker.PROCESSLIST_ID)) AS `Value`
                """,
            _ => """
                SELECT EXISTS (SELECT 1 FROM pg_catalog.pg_stat_activity WHERE datname = pg_catalog.current_database()
                    AND CASE WHEN {0}::int IS NULL THEN pg_catalog.cardinality(pg_catalog.pg_blocking_pids(pid)) > 0
                        ELSE {0}::int = ANY(pg_catalog.pg_blocking_pids(pid)) END) AS "Value"
                """
        }, new object?[] { blocker }!).SingleAsync(token);
}
