using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // Essentials 4.0 preview.3078 (ef70e5acd7fa8) shipped protocol 38 with the original 2/40/0 layout.
    private const string ReleasedSqliteDefinitions = "6a648e7f4c5f19eb8533c0a29188ba91b359417904b9077f5e7ab41fddf89570";
    private static readonly StoreFormat ReleasedSqliteDefinitionStamp = new(2, 40, 0);
    // StartLabels forbids NUL. The previous store did not record which executable was selected.
    internal const string UnknownLegacySqliteExecutable = "\0";

    internal static async Task<bool> TryUpgradeReleasedSqliteShippedAsync(KernelDb db, CancellationToken token)
    {
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        if (new SqliteConnectionStringBuilder(connection.ConnectionString).Pooling || db.RequiredFormat != StoreFormat.RootShippedBeforeAssignmentCapture)
            throw new InvalidOperationException("The released SQLite upgrade requires a dedicated current shipped connection.");

        try
        {
            await db.Database.OpenConnectionAsync(token);
            if (!await HasReleasedSqliteDefinitionsStampAsync(db, token)) return false;
            await RequireSqliteInstallConnectionAsync(db, token);
            // SQLite DROP TABLE otherwise cascades into unchanged child tables. The writer lock and two
            // foreign-key checks protect the entire rebuild. This connection is never used by the runtime.
            await db.Database.ExecuteSqlRawAsync("PRAGMA foreign_keys = OFF", token);
            await using var transaction = connection.BeginTransaction(deferred: false);
            await using var enlistment = await db.Database.UseTransactionAsync(transaction, token);
            if (!await HasReleasedSqliteDefinitionsStampAsync(db, token)) return false;

            var installed = await ReadSqliteDefinitionsAsync(db, token);
            var catalog = string.Join('\0', installed.OrderBy(definition => definition.Name, StringComparer.Ordinal)
                .SelectMany(definition => new[] { definition.Type, definition.Name, definition.Table, definition.Sql }));
            if (!Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(catalog))).Equals(ReleasedSqliteDefinitions, StringComparison.Ordinal))
                throw new StoreFormatException("The SQLite catalog does not match the released Essentials predecessor.");

            await RequireSqliteFoundationShapeAsync(db, partitions: 1, create: false, token);
            if (await db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS (SELECT 1 FROM "Nodes" WHERE "LeaseUntil" >=
                """ + SqliteCommitDialect.MillisecondClock + """ ) AS "Value" """).SingleAsync(token))
                throw new StoreFormatException("Stop every owner of the previous SQLite store before upgrading its definitions.");
            await RequireSqliteUpgradeForeignKeysAsync(db, token);

            var targetDefinitions = StoreDefinitionsRevision.Seed(db)!;
            if (db.RequiredFormat != new StoreFormat(3, 39, 1) || targetDefinitions is not { StoreSchema: 2, MessageProtocol: 40, JournalCodec: 44 })
                throw new StoreFormatException("This SQLite upgrade requires the first shipped user-task layout as its destination.");
            var expected = SqliteBaseDefinitions(db).Concat(SqliteRootDefinitions(db)).ToArray();
            await RebuildReleasedSqliteDefinitionsAsync(db, installed, expected, token);
            RequireSqliteDefinitions(await ReadSqliteDefinitionsAsync(db, token), expected);
            await RequireSqliteUpgradeForeignKeysAsync(db, token);

            var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "KernelStoreVersions" SET "MessageProtocol" = {db.RequiredFormat.MessageProtocol}
                WHERE "Id" = {StoreVersionEntity.MarkerId}
                """, token);
            changed += await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "KernelStoreVersions" SET "StoreSchema" = {targetDefinitions.StoreSchema},
                    "MessageProtocol" = {targetDefinitions.MessageProtocol}, "JournalCodec" = {targetDefinitions.JournalCodec}
                WHERE "Id" = {StoreDefinitionsRevision.MarkerId}
                """, token);
            if (changed != 2) throw new StoreFormatException("The SQLite store markers changed during the upgrade.");

            await transaction.CommitAsync(token);
            return true;
        }
        catch (SqliteException error)
        {
            throw new StoreFormatException("SQLite could not complete the released Actor store upgrade.", error);
        }
        finally
        {
            // Disposing this non-pooled connection also discards its temporary connection policy.
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> HasReleasedSqliteDefinitionsStampAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT 1 FROM main.sqlite_schema WHERE type = 'table' AND name = 'KernelStoreVersions') AS "Value"
            """).SingleAsync(token)) return false;

        var rows = await db.StoreVersions.AsNoTracking().ToDictionaryAsync(row => row.Id, token);
        return Matches(StoreVersionEntity.MarkerId, StoreFormat.RootShippedBeforeUserTasks) &&
            Matches(StoreDefinitionsRevision.MarkerId, ReleasedSqliteDefinitionStamp);

        bool Matches(int id, StoreFormat stamp) => rows.TryGetValue(id, out var row) && row.StoreSchema == stamp.StoreSchema &&
            row.MessageProtocol == stamp.MessageProtocol && row.JournalCodec == stamp.JournalCodec;
    }

    private static async Task RequireSqliteUpgradeForeignKeysAsync(KernelDb db, CancellationToken token)
    {
        if (await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT 1 FROM pragma_foreign_key_check) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The SQLite store has an invalid foreign key during the upgrade.");
    }

    private static async Task RebuildReleasedSqliteDefinitionsAsync(KernelDb db, IReadOnlyList<SqliteDefinition> installed,
        SqliteDefinition[] expected, CancellationToken token)
    {
        var target = expected.ToDictionary(definition => definition.Name, StringComparer.Ordinal);
        foreach (var trigger in installed.Where(definition => definition.Type == "trigger" && !target.ContainsKey(definition.Name)))
            await ExecuteSqliteUpgradeDefinitionAsync(db, $"DROP TRIGGER \"{trigger.Name}\"", token);
        // The operator outcome triggers used these two tables within one commit; a committed store leaves both empty.
        foreach (var table in new[] { "FoundationRootPendingOutcomes", "FoundationRootOutcomeCommit" })
            await ExecuteSqliteUpgradeDefinitionAsync(db, $"DROP TABLE \"{table}\"", token);

        await Rebuild("FoundationRootBirths", """
            "Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "FirstRevision", "Fingerprint"
            """, "\"Executable\"", """
            CASE WHEN EXISTS (SELECT 1 FROM "FoundationScheduleRoots" schedule
                WHERE schedule."Reference" = released."Reference" AND schedule."Tenant" = released."Tenant")
                THEN NULL ELSE char(0) END
            """);
        await Rebuild("FoundationPreparedRootStarts", """
            "Reference", "Tenant", "Actor", "Partition", "Operation", "Fingerprint", "Deadline", "FirstRevision"
            """, "\"Executable\"", "char(0)");
        await Rebuild("FoundationSequencedJournal", """
            "Partition", "Position", "Actor", "Revision", "FirstSequence", "LastSequence", "EntryBytes", "RecordedAt"
            """);
        await Rebuild("FoundationJournalPlayback", """
            "Partition", "Actor", "Position", "Activity", "Ordinal", "Sequence", "Revision", "CommitOrdinal", "Observation", "RecordedAt"
            """, "\"Parent\"", """json_extract("Observation", '$.Parent')""");

        var rebuilt = (await ReadSqliteDefinitionsAsync(db, token)).Select(definition => definition.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var definition in expected.Where(definition => definition.Type != "table" && !rebuilt.Contains(definition.Name)))
            await ExecuteSqliteUpgradeDefinitionAsync(db, definition.Sql, token);

        async Task Rebuild(string table, string columns, string? addedColumn = null, string? addedValue = null)
        {
            const string backup = "temp.actor_released_upgrade_rows";
            await ExecuteSqliteUpgradeDefinitionAsync(db,
                $"CREATE TEMP TABLE actor_released_upgrade_rows AS SELECT rowid AS previous_rowid, {columns} FROM \"{table}\"", token);
            await ExecuteSqliteUpgradeDefinitionAsync(db, $"DROP TABLE \"{table}\"", token);
            await ExecuteSqliteUpgradeDefinitionAsync(db, target[table].Sql, token);
            var extraColumn = addedColumn is null ? "" : ", " + addedColumn;
            var extraValue = addedValue is null ? "" : ", " + addedValue;
            await ExecuteSqliteUpgradeDefinitionAsync(db, $"""
                INSERT INTO "{table}" (rowid, {columns}{extraColumn})
                SELECT previous_rowid, {columns}{extraValue} FROM {backup} AS released
                """, token);
            await ExecuteSqliteUpgradeDefinitionAsync(db, $"DROP TABLE {backup}", token);
        }
    }

    // Only the fingerprinted installed names, the canonical definitions, and static column lists reach this method.
    private static async Task ExecuteSqliteUpgradeDefinitionAsync(KernelDb db, string sql, CancellationToken token)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(token);
    }
}
