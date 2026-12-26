using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore
{
    internal static Task RequireSqliteOperationalFormatAsync(KernelDb db, CancellationToken token) =>
        !db.Database.IsSqlite() ? Task.CompletedTask
        : db.HoldsRoots ? ReadSqliteHeadAsync(db, token) : RequireStoreVersionsAsync(db, token);

    private sealed record SqliteDefinition(string Type, string Name, string Table, string Sql);

    private static async Task RequireSqliteFoundationShapeAsync(KernelDb db, int partitions, bool create, CancellationToken token)
    {
        await RootPublicEventHost.InstallAsync(db, db.PublicEventHost, create, token);
        await RootAuthoredStandaloneEvents.InstallAsync(db, create, token);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT
                (SELECT count(*) FROM "elsa_engine_partition") = {partitions}
                AND (SELECT min("Id") FROM "elsa_engine_partition") = 0
                AND (SELECT max("Id") FROM "elsa_engine_partition") = {partitions - 1}
                AND EXISTS (SELECT 1 FROM "elsa_engine_reference_issuer"
                    WHERE "Singleton" = 1 AND typeof("Key") = 'blob' AND length("Key") = 32 AND "PartitionCount" = {partitions}) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The SQLite root issuer and partition count differ from this install. Recreate or migrate the database.");
    }

    private sealed record SqliteHead(bool SafeConnection, int? StoreSchema,
        int? MessageProtocol, int? JournalCodec, long Now, byte[]? Key, int? PartitionCount);

    private static readonly string SqliteHeadSql = FormattableString.Invariant($"""
        SELECT ({SqliteConnectionPolicy}) AS "SafeConnection",
            version."StoreSchema", version."MessageProtocol", version."JournalCodec",
            {SqliteCommitDialect.MillisecondClock} AS "Now", issuer."Key", issuer."PartitionCount"
        FROM (SELECT 1)
        LEFT JOIN main."{StoreVersionEntity.Table}" AS version ON version."Id" = {StoreVersionEntity.MarkerId}
        LEFT JOIN main."elsa_engine_reference_issuer" AS issuer ON issuer."Singleton" = 1
        """);

    /// <summary>Refuses a store of another format or an unsafe connection. The time is that of the snapshot, when this is its first query.</summary>
    internal static async Task<StoreHead> ReadSqliteHeadAsync(KernelDb db, CancellationToken token)
    {
        if (!db.Database.IsSqlite())
            throw new NotSupportedException("The store is not a SQLite database.");

        // A refusal reads again on the same connection, including outside a transaction.
        await db.Database.OpenConnectionAsync(token);
        try
        {
            SqliteHead head;
            try
            {
                head = await db.Database.SqlQueryRaw<SqliteHead>(SqliteHeadSql).SingleAsync(token);
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 1 && error.Message.Contains("no such table: main.", StringComparison.Ordinal))
            {
                // A store of another format can lack a table. Report the connection or the format rather than the table.
                await RequireSqliteInstallConnectionAsync(db, token);
                await RequireStoreVersionsAsync(db, token);
                throw new StoreFormatException("The kernel store schema is unreadable.", error);
            }

            if (!head.SafeConnection) throw new StoreFormatException(SqliteConnectionRefusal);
            RequireSnapshotFormat(db, head.StoreSchema, head.MessageProtocol, head.JournalCodec);
            return new(head.Now, head.Key is null ? null : new(head.Key, head.PartitionCount!.Value));
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private const string SqliteConnectionPolicy = """
        (SELECT ignore_check_constraints FROM pragma_ignore_check_constraints) = 0
            AND (SELECT journal_mode FROM pragma_journal_mode) IN ('delete', 'truncate', 'persist', 'wal')
            AND (SELECT synchronous FROM pragma_synchronous) >= 2
            AND NOT EXISTS (SELECT 1 FROM temp.sqlite_schema)
            AND NOT EXISTS (SELECT 1 FROM pragma_database_list WHERE name NOT IN ('main', 'temp'))
        """;

    private const string SqliteConnectionRefusal =
        "The SQLite shipped store requires a durable journal with synchronous FULL or EXTRA, CHECK constraints, and a dedicated database without temporary objects or attachments.";

    private static async Task RequireSqliteInstallConnectionAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("SELECT " + SqliteConnectionPolicy + """ AS "Value" """).SingleAsync(token))
            throw new StoreFormatException(SqliteConnectionRefusal);
    }

    private static Task<List<SqliteDefinition>> ReadSqliteDefinitionsAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<SqliteDefinition>("""
            SELECT type AS "Type", name AS "Name", tbl_name AS "Table", sql AS "Sql"
            FROM main.sqlite_schema WHERE sql IS NOT NULL AND name NOT GLOB 'sqlite_*'
            """).ToListAsync(token);
}
