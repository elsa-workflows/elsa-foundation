using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>How SQLite checks a store: the settings of a connection decide here whether a commit survives a power loss.</summary>
internal sealed partial class SqliteDialect
{
    private const string SafeConnection = """
        (SELECT ignore_check_constraints FROM pragma_ignore_check_constraints) = 0
            AND (SELECT journal_mode FROM pragma_journal_mode) IN ('delete', 'truncate', 'persist', 'wal')
            AND (SELECT synchronous FROM pragma_synchronous) >= 2
            AND NOT EXISTS (SELECT 1 FROM temp.sqlite_schema)
            AND NOT EXISTS (SELECT 1 FROM pragma_database_list WHERE name NOT IN ('main', 'temp'))
        """;

    private const string UnsafeConnection =
        "The SQLite shipped store requires a durable journal with synchronous FULL or EXTRA, CHECK constraints, and a dedicated database without temporary objects or attachments.";

    private sealed record Head(bool SafeConnection, int? StoreSchema,
        int? MessageProtocol, int? JournalCodec, long Now, byte[]? Key, int? PartitionCount);

    private static readonly string HeadSql = FormattableString.Invariant($"""
        SELECT ({SafeConnection}) AS "SafeConnection",
            version."StoreSchema", version."MessageProtocol", version."JournalCodec",
            {SqliteCommitDialect.MillisecondClock} AS "Now", issuer."Key", issuer."PartitionCount"
        FROM (SELECT 1)
        LEFT JOIN main."{StoreVersionEntity.Table}" AS version ON version."Id" = {StoreVersionEntity.MarkerId}
        LEFT JOIN main."elsa_engine_reference_issuer" AS issuer ON issuer."Singleton" = 1
        """);

    internal override async Task RequireSafeConnectionAsync(EngineDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("SELECT " + SafeConnection + """ AS "Value" """).SingleAsync(token))
            throw new StoreFormatException(UnsafeConnection);
    }

    // The time is that of the snapshot, when this is its first query.
    private async Task<StoreHead> ReadHeadAsync(EngineDb db, CancellationToken token)
    {
        // A refusal reads again on the same connection, including outside a transaction.
        await db.Database.OpenConnectionAsync(token);
        try
        {
            Head head;
            try
            {
                head = await db.Database.SqlQueryRaw<Head>(HeadSql).SingleAsync(token);
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 1 && error.Message.Contains("no such table: main.", StringComparison.Ordinal))
            {
                // A store of another format can lack a table. Report the connection or the format rather than the table.
                await RequireSafeConnectionAsync(db, token);
                await RequireStoreVersionsAsync(db, token);
                throw new StoreFormatException("The engine store schema is unreadable.", error);
            }

            if (!head.SafeConnection) throw new StoreFormatException(UnsafeConnection);
            RequireFormat(head.StoreSchema, head.MessageProtocol, head.JournalCodec);
            return new(head.Now, head.Key is null ? null : new(head.Key, head.PartitionCount!.Value));
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }
}
