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
    internal const int MessageProtocolVersion = 160;
    internal const int JournalCodecVersion = 1;

    public int Id { get; set; }
    public int StoreSchema { get; set; }
    public int MessageProtocol { get; set; }
    public int JournalCodec { get; set; }

    internal StoreFormat Format => new(StoreSchema, MessageProtocol, JournalCodec);
}

internal readonly record struct StoreFormat(int StoreSchema, int MessageProtocol, int JournalCodec)
{
    /// <summary>The format that this build reads and writes, and that the EF migrations create.</summary>
    internal static StoreFormat Current { get; } = new(StoreVersionEntity.StoreSchemaVersion,
        StoreVersionEntity.MessageProtocolVersion, StoreVersionEntity.JournalCodecVersion);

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

// The same parameters are part of every relational node upsert. A readable family currently has one
// version, represented in invariant decimal. Additional versions use ascending comma-separated values.
internal static class NodeAdvertisement
{
    internal const string Columns = "\"ReadableStoreSchema\", \"ReadableMessageProtocol\", \"ReadableJournalCodec\"";
    internal const string Parameters = "{1}, {2}, {3}";
    internal const string Update = "\"ReadableStoreSchema\" = {1}, \"ReadableMessageProtocol\" = {2}, \"ReadableJournalCodec\" = {3}";

    internal static object[] Arguments(string node) => [node, .. Current];

    private static readonly object[] Current = [Text(StoreFormat.Current.StoreSchema), Text(StoreFormat.Current.MessageProtocol), Text(StoreFormat.Current.JournalCodec)];

    private static string Text(int version) => version.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed partial class EfStore
{
    internal static async Task RequireStoreVersionsAsync(EngineDb db, CancellationToken cancellationToken)
    {
        StoreVersionEntity? stored;
        try
        {
            stored = await db.StoreVersions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == StoreVersionEntity.MarkerId, cancellationToken);
        }
        catch (Exception error) when (MissingVersionTable(error))
        {
            throw new StoreFormatException("The engine store version marker table is missing.", error);
        }
        RequireFormat(stored?.StoreSchema, stored?.MessageProtocol, stored?.JournalCodec);
    }

    internal static void RequireFormat(int? schema, int? protocol, int? codec)
    {
        if (schema is null || protocol is null || codec is null)
            throw new StoreFormatException("The engine store version marker is missing.");
        var stored = new StoreFormat(schema.Value, protocol.Value, codec.Value);
        if (stored != StoreFormat.Current)
            throw new StoreFormatException($"Unsupported engine store versions. Stored {stored}. This build reads {StoreFormat.Current}.");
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
