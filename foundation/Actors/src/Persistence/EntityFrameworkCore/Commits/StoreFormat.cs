using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;
using Npgsql;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>The three versions that say how the rows of a store are written, and the check that a store has the ones this build reads.</summary>
internal readonly record struct StoreFormat(int StoreSchema, int MessageProtocol, int JournalCodec)
{
    /// <summary>The format that this build reads and writes, and that the EF migrations create.</summary>
    internal static StoreFormat Current { get; } = new(StoreVersionEntity.StoreSchemaVersion,
        StoreVersionEntity.MessageProtocolVersion, StoreVersionEntity.JournalCodecVersion);

    public override string ToString() =>
        $"schema={StoreSchema}, message protocol={MessageProtocol}, journal codec={JournalCodec}";

    /// <summary>Reads the marker of a store and refuses the store when the marker is missing or holds another format than <see cref="Current"/>.</summary>
    internal static async Task RequireStoredAsync(ActorDb db, CancellationToken cancellationToken)
    {
        StoreVersionEntity? stored;
        try
        {
            stored = await db.StoreVersions.AsNoTracking().SingleOrDefaultAsync(row => row.Id == StoreVersionEntity.MarkerId, cancellationToken);
        }
        catch (Exception error) when (MissingTable(error))
        {
            throw new StoreFormatException("The engine store version marker table is missing.", error);
        }
        RequireCurrent(stored?.StoreSchema, stored?.MessageProtocol, stored?.JournalCodec);
    }

    /// <summary>Refuses the versions that a marker row holds when one is missing or they are not <see cref="Current"/>.</summary>
    internal static void RequireCurrent(int? schema, int? protocol, int? codec)
    {
        if (schema is null || protocol is null || codec is null)
            throw new StoreFormatException("The engine store version marker is missing.");
        var stored = new StoreFormat(schema.Value, protocol.Value, codec.Value);
        if (stored != Current)
            throw new StoreFormatException($"Unsupported engine store versions. Stored {stored}. This build reads {Current}.");
    }

    /// <summary>
    /// Whether a database error says that a table does not exist. Only SQLite's error is tested for the marker table's name; on the
    /// other databases any missing table counts, and the callers' statements read the marker table.
    /// </summary>
    internal static bool MissingTable(Exception error) => error switch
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
