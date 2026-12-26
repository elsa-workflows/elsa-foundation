using System.Runtime.CompilerServices;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MySql.Data.MySqlClient;
using Npgsql;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed class StoreVersionEntity
{
    internal const string Table = "elsa_engine_store_version";
    internal const int MarkerId = 1;
    internal const int StoreSchemaVersion = 3;
    internal const int MessageProtocolVersion = 2;
    internal const int JournalCodecVersion = 1;

    public int Id { get; set; }
    public int StoreSchema { get; set; }
    public int MessageProtocol { get; set; }
    public int JournalCodec { get; set; }

    internal StoreFormat Format => new(StoreSchema, MessageProtocol, JournalCodec);
}

internal readonly record struct StoreFormat(int StoreSchema, int MessageProtocol, int JournalCodec)
{
    /// <summary>The plain store, which the contract checks and simulations use.</summary>
    internal static StoreFormat Plain { get; } = new(StoreVersionEntity.StoreSchemaVersion,
        StoreVersionEntity.MessageProtocolVersion, StoreVersionEntity.JournalCodecVersion);

    /// <summary>The store of a host, which the EF migrations create.</summary>
    internal static StoreFormat Shipped { get; } = Plain with { MessageProtocol = 160 };

    public override string ToString() =>
        $"schema={StoreSchema}, message protocol={MessageProtocol}, journal codec={JournalCodec}";
}

/// <summary>What a tenant's run looks like in the store of a host.</summary>
internal static class RootState
{
    /// <summary>Every checkpoint state starts with this, and a read refuses a state that does not.</summary>
    internal const string Prefix = StoredState.Family + "13:public-root-composed:timed-jobs+stable-body+replies:";

    internal static bool Ends(InstanceStatus status) =>
        status is InstanceStatus.Finished or InstanceStatus.Cancelled or InstanceStatus.Faulted;
}

// EF caches one model per key, and a context type has two stores.
internal sealed class KernelModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime) => context is KernelDb db
        ? (context.GetType(), db.HoldsRoots, designTime)
        : (context.GetType(), designTime);
}

// The same parameters are part of every relational node upsert. A readable family currently has one
// version, represented in invariant decimal. Additional versions use ascending comma-separated values.
internal static class NodeAdvertisement
{
    internal const string Columns = "\"ReadableStoreSchema\", \"ReadableMessageProtocol\", \"ReadableJournalCodec\"";
    internal const string Parameters = "{1}, {2}, {3}";
    internal const string Update = "\"ReadableStoreSchema\" = {1}, \"ReadableMessageProtocol\" = {2}, \"ReadableJournalCodec\" = {3}";

    private static readonly string Schema = StoreVersionEntity.StoreSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private static readonly string Codec = StoreVersionEntity.JournalCodecVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal static object[] Arguments(string node, long? lease = null, int messageProtocol = StoreVersionEntity.MessageProtocolVersion)
    {
        var protocol = messageProtocol.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return lease is { } ms ? [node, Schema, protocol, Codec, ms] : [node, Schema, protocol, Codec];
    }
}

public sealed partial class EfStore
{
    internal static async Task RequireStoreVersionsAsync(KernelDb db, CancellationToken cancellationToken) =>
        RequireFormat(db, await ReadStoreFormatAsync(db, locked: false, cancellationToken));

    internal static async Task LockCompatibleStoreFormatAsync(KernelDb db, CancellationToken cancellationToken)
    {
        var stored = await ReadStoreFormatAsync(db, locked: true, cancellationToken);
        // The locked read can wait for a migration. Read the row again after the lock on the same transaction.
        if (db.HoldsRoots && db.Database.IsNpgsql()) stored = await ReadStoreFormatAsync(db, locked: false, cancellationToken);
        RequireFormat(db, stored);
    }

    private static void RequireFormat(KernelDb db, StoreFormat stored) =>
        RequireSnapshotFormat(db, stored.StoreSchema, stored.MessageProtocol, stored.JournalCodec);

    internal static void RequireSnapshotFormat(KernelDb db, int? schema, int? protocol, int? codec)
    {
        if (schema is null || protocol is null || codec is null)
            throw new StoreFormatException("The kernel store version marker is missing.");
        var stored = new StoreFormat(schema.Value, protocol.Value, codec.Value);
        if (stored != db.RequiredFormat)
            throw new StoreFormatException($"Unsupported kernel store versions. Stored {stored}. This build reads {db.RequiredFormat}.");
    }

    private static async Task<StoreFormat> ReadStoreFormatAsync(KernelDb db, bool locked, CancellationToken cancellationToken)
    {
        List<StoreVersionEntity> rows;
        try
        {
            var sql = locked ? LockedFormatSql(db) : null;
            rows = sql is null
                ? await db.StoreVersions.AsNoTracking().Where(row => row.Id == StoreVersionEntity.MarkerId).ToListAsync(cancellationToken)
                : await db.StoreVersions.FromSqlRaw(sql, StoreVersionEntity.MarkerId).AsNoTracking()
                    .ToListAsync(cancellationToken);
        }
        catch (Exception error) when (MissingVersionTable(error))
        {
            throw new StoreFormatException("The kernel store version marker table is missing.", error);
        }

        var stored = rows.SingleOrDefault(row => row.Id == StoreVersionEntity.MarkerId)
            ?? throw new StoreFormatException("The kernel store version marker is missing.");
        return stored.Format;
    }

    // SQLite holds its writer transaction, so it locks no row.
    private static string? LockedFormatSql(KernelDb db)
    {
        if (db.Database.IsSqlite()) return null;
        if (db.Database.IsSqlServer()) return """SELECT * FROM "elsa_engine_store_version" WITH (HOLDLOCK, ROWLOCK) WHERE "Id" = {0}""";
        const string sql = """SELECT * FROM "elsa_engine_store_version" WHERE "Id" = {0} FOR SHARE""";
        return db.Database.IsNpgsql() ? sql : sql.Replace('"', '`');
    }

    internal static bool MissingVersionTable(Exception error) => error switch
    {
        PostgresException { SqlState: PostgresErrorCodes.UndefinedTable } => true,
        SqlException { Number: 208 } => true,
        MySqlException { Number: 1146 } => true,
        // SQLite reports both missing tables and ordinary SQL errors as SQLITE_ERROR.
        SqliteException { SqliteErrorCode: 1 } sqlite =>
            sqlite.Message.Contains("no such table: " + StoreVersionEntity.Table, StringComparison.Ordinal),
        _ => false
    };
}

// PostgreSQL only. A pinned operation at READ COMMITTED holds the shared form of one transaction-level advisory lock,
// keyed from the marker table, from its first statement to its end. Unlike a row lock it costs no transaction id and
// no WAL record. An operation at REPEATABLE READ or SERIALIZABLE locks the marker row instead, because the statement
// that would take the advisory lock fixes its snapshot.
//
// A migration that changes the marker while hosts run must take the exclusive form (pg_advisory_xact_lock with the same
// key) and lock the marker row FOR UPDATE. The key is the marker table's OID, so two stores in one database have two locks.
// The class is apart from the lock that prepares a new store (48602345).
internal static class StoreFormatLock
{
    // Returns the OID the lock was keyed from. The marker read that follows must come from that table.
    internal const string SharedSql = """
        SELECT marker.oid, pg_catalog.pg_advisory_xact_lock_shared(48602346, (marker.oid::bigint - 2147483648)::integer)
        FROM pg_catalog.pg_class marker WHERE marker.oid = pg_catalog.to_regclass('"elsa_engine_store_version"')
        """;
}
