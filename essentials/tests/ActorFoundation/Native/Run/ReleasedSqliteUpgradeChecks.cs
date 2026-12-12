using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Kernel.Foundation.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Kernel.Native.Run;

internal static class ReleasedSqliteUpgradeChecks
{
    private static readonly RootPublicEventHost EventHost = new("workflow", false);
    private const string JournalAndPlayback = """
        INSERT INTO "Journal" VALUES (0, 1, 'fixture-playback', 1,
            '[{"NativeStructure":1,"Kind":2,"At":100,"Frame":"outer","Node":"parent"},
              {"NativeStructure":1,"Kind":2,"At":101,"Frame":"inner","Node":"child","Parent":"outer"}]');
        INSERT INTO "FoundationSequencedJournal" VALUES (0, 1, 'fixture-playback', 1, 1, 2, 1, 100);
        """;

    internal static async Task RunAsync(CancellationToken token)
    {
        var folder = Directory.CreateTempSubdirectory("actor-released-sqlite");
        try
        {
            var path = Path.Combine(folder.FullName, "released.db");
            var options = SqliteEmbeddedHosting.HostingOptions(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                ForeignKeys = true,
                Pooling = false
            }.ToString());
            await using var old = KernelDb.ForSqliteRootShipped(options, StoreFormat.RootShippedBeforeUserTasks, EventHost);
            await EfStore.InstallSqliteShippedAsync(old, 1, token);
            await RestoreReleasedCatalogAsync(old, token);
            await ExecuteAsync(old, """
                INSERT INTO "FoundationRootBirths" (rowid, "Reference", "Tenant", "Actor", "Partition", "Creation",
                    "Creator", "FirstRevision", "Fingerprint") VALUES
                    (41, 'fixture-birth', 'scope-format-upgrade', 'fixture-actor', 0, 1, 'fixture', 1, 'fingerprint'),
                    (42, 'fixture-schedule', 'scope-format-upgrade', 'fixture-scheduler', 0, 1, 'fixture', 1, 'fingerprint');
                INSERT INTO "FoundationScheduleRoots" VALUES
                    ('scope-format-upgrade', 'fixture-schedule-key', 'fixture-definition', 'fixture-schedule', 'schedule');
                INSERT INTO "FoundationPreparedRootStarts" VALUES (printf('%064d', 1), 'scope-format-upgrade', 'fixture-pending', 0,
                    printf('%064d', 2), printf('%067d', 3), 9007199254740991, 1);
                """ + JournalAndPlayback, token);
            var originalCatalog = await CatalogAsync(old, token);
            var oldSnapshot = Path.Combine(folder.FullName, "rollback.db");
            File.Copy(path, oldSnapshot);
            var candidate = new SqliteEmbeddedFoundation(path, "released-upgrade", "workflow");

            await ExecuteAsync(old, """
                CREATE INDEX "fixture_unrecognized_catalog" ON "Journal" ("Revision")
                """, token);
            await RefusesAsync(() => candidate.UpgradeShippedFormatAsync(token), "catalog does not match");
            await old.Database.ExecuteSqlRawAsync("DROP INDEX fixture_unrecognized_catalog", token);

            await ExecuteAsync(old, """
                INSERT INTO "Nodes" ("Id", "SeenAt", "LeaseUntil") VALUES ('fixture-owner', 1, 9007199254740991)
                """, token);
            await RefusesAsync(() => candidate.UpgradeShippedFormatAsync(token), "Stop every owner");
            await old.Database.ExecuteSqlRawAsync("DELETE FROM Nodes", token);

            await ExecuteAsync(old, """
                INSERT INTO "Journal" VALUES (0, 2, 'fixture-playback', 1, '{}');
                INSERT INTO "FoundationSequencedJournal" VALUES (0, 2, 'fixture-playback', 1, 3, 3, 1, 110);
                """, token);
            try
            {
                await candidate.UpgradeShippedFormatAsync(token);
                throw new InvalidOperationException("The upgrade accepted two journal entries claiming the same actor revision.");
            }
            catch (StoreFormatException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 2067 }) { }
            await VerifyPriorAsync(old, originalCatalog, token);
            Require(await ScalarAsync(old, """(SELECT count(*) FROM "FoundationSequencedJournal") = 2""", token),
                "A failed rebuild must retain both journal entries.");
            await old.Database.ExecuteSqlRawAsync("DELETE FROM Journal WHERE Position = 2", token);

            Require(await candidate.UpgradeShippedFormatAsync(token), "The released predecessor must advance.");
            Require(!await candidate.UpgradeShippedFormatAsync(token), "The released upgrade must be idempotent.");
            await candidate.InstallShippedAsync(token);
            Require(await ScalarAsync(old, """
                (SELECT "MessageProtocol" FROM "KernelStoreVersions" WHERE "Id" = 1) = 40
                AND (SELECT "MessageProtocol" FROM "KernelStoreVersions" WHERE "Id" = 2) = 41
                AND (SELECT "JournalCodec" FROM "KernelStoreVersions" WHERE "Id" = 2) = 24
                AND EXISTS (SELECT 1 FROM "FoundationRootBirths" WHERE rowid = 41 AND "Reference" = 'fixture-birth')
                AND EXISTS (SELECT 1 FROM "FoundationScheduleRoots" schedule JOIN "FoundationRootBirths" birth
                    ON birth."Reference" = schedule."Reference" AND birth."Tenant" = schedule."Tenant"
                    WHERE schedule."Key" = 'fixture-schedule-key' AND birth.rowid = 42 AND birth."Executable" IS NULL)
                AND EXISTS (SELECT 1 FROM "FoundationPreparedRootStarts" WHERE "Actor" = 'fixture-pending')
                AND EXISTS (SELECT 1 FROM "FoundationSequencedJournal" WHERE "Position" = 1 AND "Actor" = 'fixture-playback')
                AND EXISTS (SELECT 1 FROM "FoundationJournalPlayback" WHERE "Activity" = 'inner' AND "Parent" = 'outer')
                AND EXISTS (SELECT 1 FROM "FoundationJournalPlaybackScopes" WHERE "Scope" = 'outer' AND "Activity" = 'inner')
                AND NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check)
                """, token), "The upgrade must preserve identities, journal, playback ancestry and dependent rows.");
            var scope = EmbeddedTenant.Bind("scope-format-upgrade");
            Require(await candidate.HasLiveExecutableAsync(scope, "fixture-executable", token) is null,
                "A migrated root must retain executable protection when its source label is unknown.");
            await ExecuteAsync(old, "DELETE FROM FoundationRootBirths WHERE Reference = 'fixture-birth'", token);
            Require(await candidate.HasLiveExecutableAsync(scope, "fixture-executable", token) is null,
                "A migrated prepared start must retain protection while the original label is unknown.");
            await ExecuteAsync(old, "DELETE FROM FoundationPreparedRootStarts WHERE Actor = 'fixture-pending'", token);
            Require(await candidate.HasLiveExecutableAsync(scope, "fixture-executable", token) is false,
                "An identified schedule owner must leave workflow executable retention unchanged.");

            var snapshotOptions = SqliteEmbeddedHosting.HostingOptions(new SqliteConnectionStringBuilder
            {
                DataSource = oldSnapshot,
                Pooling = false,
                ForeignKeys = true
            }.ToString());
            await using var rollback = KernelDb.ForSqliteRootShipped(snapshotOptions, StoreFormat.RootShippedBeforeUserTasks, EventHost);
            await VerifyPriorAsync(rollback, originalCatalog, token);
            Console.WriteLine("sqlite: released catalog upgrade, retained playback and unknown labels, atomic failure, and stopped-copy rollback passed.");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static async Task RestoreReleasedCatalogAsync(KernelDb db, CancellationToken token)
    {
        using var stream = typeof(ReleasedSqliteUpgradeChecks).Assembly
            .GetManifestResourceStream("Kernel.Native.Run.ReleasedSqlitePredecessor.sql")!;
        using var reader = new StreamReader(stream);
        await ExecuteAsync(db, await reader.ReadToEndAsync(token), token);
    }

    private static Task<List<string>> CatalogAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT "sql" AS "Value" FROM sqlite_schema WHERE "sql" IS NOT NULL AND "name" NOT GLOB 'sqlite_*' ORDER BY "name"
            """).ToListAsync(token);

    private static async Task VerifyPriorAsync(KernelDb db, List<string> catalog, CancellationToken token)
    {
        Require((await CatalogAsync(db, token)).SequenceEqual(catalog) && await ScalarAsync(db, """
            (SELECT "MessageProtocol" FROM "KernelStoreVersions" WHERE "Id" = 1) = 38
            AND (SELECT "JournalCodec" FROM "KernelStoreVersions" WHERE "Id" = 2) = 0
            AND EXISTS (SELECT 1 FROM "FoundationRootBirths" WHERE rowid = 41 AND "Reference" = 'fixture-birth')
            AND EXISTS (SELECT 1 FROM "FoundationJournalPlaybackScopes" WHERE "Scope" = 'outer' AND "Activity" = 'inner')
            AND NOT EXISTS (SELECT 1 FROM pragma_foreign_key_check)
            """, token), "A stopped rollback copy or a failed upgrade must preserve the predecessor rows and catalog.");
    }

    private static async Task ExecuteAsync(KernelDb db, string sql, CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(token);
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static async Task<bool> ScalarAsync(KernelDb db, string expression, CancellationToken token)
    {
        await db.Database.OpenConnectionAsync(token);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "SELECT " + expression;
            return Convert.ToInt64(await command.ExecuteScalarAsync(token)) == 1;
        }
        finally { await db.Database.CloseConnectionAsync(); }
    }

    private static async Task RefusesAsync(Func<Task<bool>> attempt, string reason)
    {
        try { await attempt(); }
        catch (StoreFormatException error) when (error.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("The SQLite upgrade did not refuse the fixture: " + reason);
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
