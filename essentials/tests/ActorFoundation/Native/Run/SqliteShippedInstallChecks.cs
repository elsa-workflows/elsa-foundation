using Elsa.ActorFoundation.TestSupport;
using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Postgres;
using Kernel.Foundation.Sqlite;
using Kernel.Runtime;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Kernel.Native.Run;

internal static class SqliteShippedInstallChecks
{
    private const int SqliteError = 1;
    private const int CheckConstraint = 275;
    private const int ForeignKeyConstraint = 787;
    private const int TriggerConstraint = 1811;
    private const int DataTypeConstraint = 3091;
    // Since #6350 the owned writer writes the ranges; a second range at one revision breaks the table's unique key.
    private const string IncreasingJournalRevisions = "UNIQUE constraint failed: FoundationSequencedJournal.Partition, FoundationSequencedJournal.Actor, FoundationSequencedJournal.Revision";
    private const int UniqueConstraint = 2067;

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var folder = Directory.CreateTempSubdirectory("sqlite-shipped-install");
        var path = Path.Combine(folder.FullName, "kernel.db");
        DbContextOptions<KernelDb> Options(bool foreignKeys = true) =>
            new DbContextOptionsBuilder<KernelDb>().UseSqlite(new SqliteConnectionStringBuilder
            { DataSource = path, ForeignKeys = foreignKeys, Pooling = false }.ToString()).Options;
        KernelDb New(bool foreignKeys = true) => KernelDb.ForSqliteRootShipped(Options(foreignKeys), publicEventHost: new("workflow", false));

        try
        {
            await RefusedAsync<ArgumentException>(() => SqliteEmbeddedHosting.InstallShippedAsync(path, "", false, token),
                "the public SQLite install refuses an empty root actor type");
            await RefusedAsync<ArgumentException>(() => SqliteEmbeddedHosting.InstallShippedAsync(path, "actor\0type", false, token),
                "the public SQLite install refuses a malformed root actor type");
            Require(!File.Exists(path), "invalid root actor types leave the SQLite path untouched");

            await using var db = New();
            await EfStore.InstallSqliteShippedAsync(db, 2, token);
            var initialKey = await IssuerKeyAsync();
            await EfStore.InstallSqliteShippedAsync(db, 2, token);
            var reinstalledKey = await IssuerKeyAsync();
            Require(initialKey.SequenceEqual(reinstalledKey) && await db.Partitions.CountAsync(token) == 2,
                "a clean SQLite shipped install and its reinstall keep one issuer and the requested partitions");

            const string invalidTenant = "tenant\0invalid";
            await RefusedAsync<SqliteException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationRootBirths" ("Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                VALUES ('tenant-test', {invalidTenant}, 'tenant-test', 0, 1, 'creator', 'fingerprint')
                """, token), "SQLite refuses an embedded NUL in a tenant name", CheckConstraint);
            await CheckStoredRulesAsync(db, token);
            var staged = new EfStore(() => New(), postgres: false);
            var ordinary = new EfStore(() => new KernelDb(Options()), postgres: false);
            (string Name, Func<EfStore, Task> Run)[] operations =
            [
                ("generic install", store => store.CreateAsync(2)),
                ("take", store => store.TakeAsync(0, "owner", TimeSpan.FromSeconds(10), token).AsTask()),
                ("heartbeat", store => store.HeartbeatAsync("owner", TimeSpan.FromSeconds(10), token).AsTask()),
                ("fence", store => store.FenceAsync([new(0, 0, 0, 1)], token).AsTask()),
                ("release", store => store.ReleaseAsync([new(0, 0, 0)], token).AsTask()),
                ("single poll", store => store.PollAsync(0, 1, TimeSpan.Zero, 1, token).AsTask()),
                ("set poll", store => store.PollAsync([new(0, 1, 0)], TimeSpan.Zero, 1, token).AsTask()),
                ("ordinary send", store => store.AddAsync(new("ordinary", InstanceRef.In(0, "root"), "advance"), token).AsTask()),
                ("event publish", store => store.PublishAsync(new("topic", "event", null, 10), token).AsTask()),
                ("subscription", store => store.SubscribeAsync(new("topic", "root", "wait"), token).AsTask())
            ];
            foreach (var (name, run) in operations)
            {
                await RefusedAsync<NotSupportedException>(() => run(staged), $"the SQLite install profile refuses {name}");
                await RefusedAsync<StoreFormatException>(() => run(ordinary), $"the ordinary SQLite profile refuses {name} on the shipped file");
            }
            await using (var wrongProvider = PostgresPreviewHosting.CreateShippedContext(Options()))
                await RefusedAsync<NotSupportedException>(() => Task.FromResult(wrongProvider.Model),
                    "the PostgreSQL shipped context refuses SQLite at model build");

            await RefusedAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
                UPDATE "KernelStoreVersions" SET "MessageProtocol" = 'wrong-revision'
                """, token), "SQLite requires integer version fields", DataTypeConstraint);
            await RefusedAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
                UPDATE "FoundationRootIssuer" SET "Key" = 'abcdefghijklmnopqrstuvwxyzabcdef'
                """, token), "SQLite requires a BLOB issuer key", DataTypeConstraint);
            var versions = db.StoreVersions.Where(row => row.Id == StoreVersionEntity.MarkerId);

            var verified = new SqliteAdmissionDefinitions();
            Task VerifyOperationalFormatAsync() => EfStore.RequireSqliteRootAdmissionAsync(db, verified, token);
            await VerifyOperationalFormatAsync();
            await versions.ExecuteUpdateAsync(row => row.SetProperty(x => x.MessageProtocol, StoreFormat.RootShipped.MessageProtocol - 1), token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses the previous shipped protocol");
            await RefusedAsync<StoreFormatException>(VerifyOperationalFormatAsync,
                "the warm SQLite operational check still reads the live protocol marker");
            var tenant = ContractScopes.Bind("retention-compatibility");
            var policy = new EfStore(() => KernelDb.ForSqliteRootRuntime(Options(), verified), postgres: false);
            await RefusedAsync<StoreFormatException>(() => policy.ReadRootRetentionPolicyAsync(tenant, "workflow", token),
                "the SQLite retention policy reader refuses the previous shipped protocol");
            await RefusedAsync<StoreFormatException>(() => policy.TryApplyRootRetentionPolicyAsync(tenant, "workflow", 0, new(), 0, confirmation: null, token),
                "the SQLite retention policy activation refuses the previous shipped protocol");
            await versions.ExecuteUpdateAsync(row => row.SetProperty(x => x.MessageProtocol, StoreFormat.RootShipped.MessageProtocol), token);
            var marker = StoreDefinitionsRevision.Seed(db)!;
            await db.StoreVersions.Where(row => row.Id == marker.Id).ExecuteUpdateAsync(
                row => row.SetProperty(x => x.MessageProtocol, marker.MessageProtocol - 1), token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses the previous install-only definitions revision");
            await RefusedAsync<StoreFormatException>(VerifyOperationalFormatAsync,
                "the warm SQLite operational check still reads the live definitions revision");
            await db.StoreVersions.Where(row => row.Id == marker.Id).ExecuteUpdateAsync(
                row => row.SetProperty(x => x.MessageProtocol, marker.MessageProtocol + 1), token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses an unsupported definitions revision");
            await db.StoreVersions.Where(row => row.Id == marker.Id).ExecuteUpdateAsync(
                row => row.SetProperty(x => x.StoreSchema, marker.StoreSchema + 1)
                    .SetProperty(x => x.MessageProtocol, marker.MessageProtocol), token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses a definitions marker for a different engine");
            await db.StoreVersions.Where(row => row.Id == marker.Id).ExecuteDeleteAsync(token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses an absent definitions marker");
            db.StoreVersions.Add(marker);
            await db.SaveChangesAsync(token);

            await using (var uncheckedForeignKeys = New(foreignKeys: false))
                await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(uncheckedForeignKeys, 2, token),
                    "SQLite refuses a connection with foreign keys disabled");

            await db.Database.OpenConnectionAsync(token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = OFF", token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses installation without a durable journal");
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL", token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous = NORMAL", token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses installation when WAL commits are not synced at commit");
            await RefusedAsync<StoreFormatException>(VerifyOperationalFormatAsync,
                "the warm SQLite operational check refuses synchronous NORMAL");
            await db.Database.ExecuteSqlRawAsync("PRAGMA synchronous = FULL", token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = DELETE", token);
            await CheckHostingPinsFullSynchronousAsync(folder.FullName, token);
            await db.Database.ExecuteSqlRawAsync("PRAGMA ignore_check_constraints = ON", token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses installation with CHECK constraints disabled");
            await RefusedAsync<StoreFormatException>(VerifyOperationalFormatAsync,
                "the warm SQLite operational check refuses disabled CHECK constraints");
            await db.Database.ExecuteSqlRawAsync("PRAGMA ignore_check_constraints = OFF", token);
            await db.Database.ExecuteSqlRawAsync("""CREATE TEMP TABLE "Instances" ("Id" TEXT)""", token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses temporary objects that can shadow the main schema");
            await RefusedAsync<StoreFormatException>(VerifyOperationalFormatAsync,
                "the warm SQLite operational check still refuses temporary objects");
            await db.Database.ExecuteSqlRawAsync("""DROP TABLE temp."Instances" """, token);
            await db.Database.ExecuteSqlRawAsync("""ATTACH DATABASE ':memory:' AS unexpected""", token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses an attached database");
            await RefusedAsync<StoreFormatException>(VerifyOperationalFormatAsync,
                "the warm SQLite operational check still refuses an attachment");
            await db.Database.ExecuteSqlRawAsync("DETACH DATABASE unexpected", token);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER unexpected_trigger BEFORE INSERT ON Journal BEGIN SELECT 1; END
                """, token);
            await RefusedAsync<StoreFormatException>(() => EfStore.InstallSqliteShippedAsync(db, 2, token),
                "SQLite refuses a trigger the engine does not install");
            await RefusedAsync<StoreFormatException>(VerifyOperationalFormatAsync,
                "a SQLite schema change forces the warm operational check to read the full catalog");
            return 0;

            Task<byte[]> IssuerKeyAsync() => db.Database.SqlQueryRaw<byte[]>("""
                SELECT "Key" AS "Value" FROM "FoundationRootIssuer" WHERE "Singleton" = 1
                """).SingleAsync(token);
        }
        finally { folder.Delete(recursive: true); }
    }

    // What the tables themselves refuse, and the list rows the writer projects from a checkpoint.
    internal static async Task CheckStoredRulesAsync(KernelDb db, CancellationToken token)
    {
        await SeedAsync("direct", InstanceStatus.Running, qualified: false);
        await SeedAsync("atomic", InstanceStatus.Running);
        await SeedAsync("parked", InstanceStatus.Faulted);
        await RefusedAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
            UPDATE "Instances" SET "Retired" = 2 WHERE "Id" = 'direct'
            """, token), "SQLite keeps the retirement flag in the Boolean domain", CheckConstraint);
        await RefusedAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
            UPDATE "Instances" SET "NextJobGeneration" = 'wrong-type' WHERE "Id" = 'direct'
            """, token), "SQLite keeps job generations in the integer domain", DataTypeConstraint);
        await RefusedAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("""
            UPDATE "Instances" SET "FoundationParkClearing" = 'operation' WHERE "Id" = 'direct'
            """, token), "the Park clearing columns require the paired count and a parked root", CheckConstraint);

        // Both roots are listed before they retire, so the retirement below must remove their rows (the writer's delete).
        await ProjectRootsAsync();
        Require(await db.Database.SqlQueryRaw<long>("""
            SELECT COUNT(*) AS "Value" FROM "FoundationActorList" WHERE "Reference" IN ('atomic', 'parked')
            """).SingleAsync(token) == 2, "the running and parked roots are listed before they retire");
        await RetireAsync("atomic");
        await RetireAsync("parked");
        await ProjectRootsAsync();
        Require(!await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT 1 FROM "FoundationActorList" WHERE "Reference" IN ('atomic', 'parked')) AS "Value"
            """).SingleAsync(token), "retirement removes the running and parked actor projections");
        Require(await db.Database.SqlQueryRaw<bool>("""
            SELECT wr AS "Value" FROM pragma_table_list WHERE schema = 'main' AND name = 'Instances'
            """).SingleAsync(token), "the SQLite checkpoint table uses only its declared primary key for row identity");

        await SeedAsync("projected", InstanceStatus.Running);
        var initial = await ReadProjectionAsync("projected");
        Require(initial is { Status: InstanceStatus.Running, EndedAt: null, TerminalRevision: null, ParkAt: null, ParkFault: null, ParkRevision: null }
            && initial.Header == ProjectionHeader
            && initial.Type == "\"model\\u0000suffix\\\\escape\""
            && initial.Labels == """[{"Key":"label\u0000key","Value":"value\\escape"}]""",
            "the actor list projects public header fields with their encoded strings intact");
        await db.Database.ExecuteSqlRawAsync("""
            UPDATE "Instances" SET "Status" = 2, "Revision" = 2, "FoundationWriteRevision" = 2,
                "FoundationParkAt" = 200, "FoundationParkRevision" = 2, "Fault" = 'opened'
            WHERE "Id" = 'projected'
            """, token);
        Require(await ReadProjectionAsync("projected") is { Status: InstanceStatus.Faulted, ParkAt: 200, ParkFault: "opened", ParkRevision: 2 },
            "the actor list projects Park metadata alongside the changed checkpoint status");
        Require(await EndParkAsync("projected", 3, InstanceStatus.Faulted) == 1 &&
            await ReadProjectionAsync("projected") is { Status: InstanceStatus.Faulted, EndedAt: 300, TerminalRevision: 3,
                ParkAt: null, ParkRevision: null, ParkFault: null },
            "the actor list projects the terminal mark and clears the Park metadata");
        if (!db.UsesRootSequencedJournal) return;
        await JournalAsync("projected", revision: 4, """{"Outcome":"terminated","Operation":"operator/test","Cleared":1}""");
        await RefusedAsync<SqliteException>(() => JournalAsync("projected", revision: 4, """{"Outcome":"refused","Reason":"parked"}"""),
            "the sequenced journal refuses a second entry at one revision", sqliteCode: UniqueConstraint, sqliteMessage: IncreasingJournalRevisions);

        async Task<ActorProjection> ReadProjectionAsync(string reference)
        {
            await ProjectRootsAsync();
            return await db.Database.SqlQuery<ActorProjection>($"""
                SELECT "Status", "EndedAt", "TerminalRevision", "Header", "Type", "Labels", "ParkAt", "ParkFault", "ParkRevision"
                FROM "FoundationActorList" WHERE "Tenant" = 'tenant' AND "Reference" = {reference}
                """).SingleAsync(token);
        }

        // Since #6350 the writer projects each root's list and history rows after its checkpoint statement; these fixtures
        // write checkpoints with raw statements, so the projection runs here, from the rows, before each read.
        async Task ProjectRootsAsync()
        {
            foreach (var id in await db.Database.SqlQueryRaw<string>("""
                SELECT "Id" AS "Value" FROM "Instances" WHERE "FoundationReference" IS NOT NULL
                """).ToListAsync(token))
                await EfStore.WriteRootListAsync(db, id, null, token);
        }

        Task<int> EndParkAsync(string id, long revision, InstanceStatus status) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Instances" SET "Status" = {(int)status}, "Revision" = {revision}, "FoundationWriteRevision" = {revision},
                "FoundationTerminalRevision" = {revision}, "FoundationTerminalAt" = 300, "FoundationParkAt" = NULL,
                "FoundationParkRevision" = NULL, "FoundationParkClearing" = NULL, "FoundationParkClearingKind" = NULL, "FoundationParkCleared" = NULL
            WHERE "Id" = {id}
            """, token);

        Task<int> RetireAsync(string id) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Instances" SET "Retired" = 1, "Status" = {(int)InstanceStatus.Cancelled}, "Revision" = 2,
                "FoundationWriteRevision" = 2, "FoundationTerminalRevision" = 2, "FoundationTerminalAt" = 100,
                "FoundationHeader" = NULL, "FoundationParkAt" = NULL, "FoundationParkRevision" = NULL
            WHERE "Id" = {id}
            """, token);

        // A raw journal row, and its sequenced range as the owned writer writes it (#6350): both or neither.
        async Task<int> JournalAsync(string id, long revision, string entries)
        {
            if (!db.UsesRootSequencedJournal) return await InsertAsync();
            var outer = db.Database.CurrentTransaction;
            await using var own = outer is null ? await db.Database.BeginTransactionAsync(token) : null;
            if (outer is not null) await outer.CreateSavepointAsync("raw_journal", token);
            try
            {
                var inserted = await InsertAsync();
                await db.Database.ExecuteSqlRawAsync(WorkflowHistoryStatements.For(db).JournalRanges("""
                    (SELECT 0 AS "vPartition", (SELECT max("Position") FROM "Journal") AS "vPosition", {0} AS "vCount") r
                    """), [EfStore.SequencedJournalEntryCount(entries)], token);
                if (own is not null) await own.CommitAsync(token);
                else await outer!.ReleaseSavepointAsync("raw_journal", token);
                return inserted;
            }
            catch
            {
                if (outer is not null) await outer.RollbackToSavepointAsync("raw_journal", token);
                throw;
            }

            Task<int> InsertAsync() => db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Journal" ("Partition", "Position", "Instance", "Revision", "Entries")
                VALUES (0, (SELECT coalesce(max("Position"), 0) + 1 FROM "Journal"), {id}, {revision}, {entries})
                """, token);
        }

        async Task SeedAsync(string id, InstanceStatus status, bool qualified = true, string? jobs = null)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationRootBirths" ("Reference", "Tenant", "Actor", "Partition", "Creation", "Creator", "Fingerprint")
                VALUES ({id}, 'tenant', {id}, 0, 1, {id}, 'fingerprint')
                """, token);
            db.Instances.Add(new InstanceEntity
            {
                Id = id, Partition = 0, Model = "model", Definition = "definition", State = "null",
                Status = status, Revision = 1, NextJobGeneration = 1, Jobs = jobs,
                Fault = status == InstanceStatus.Faulted ? "seeded fault" : null
            });
            await db.SaveChangesAsync(token);
            if (qualified) await BindAsync(id, status);
        }

        async Task BindAsync(string id, InstanceStatus status)
        {
            var parkedAt = status == InstanceStatus.Faulted ? (long?)100 : null;
            var parkRevision = parkedAt.HasValue ? (long?)1 : null;
            var terminalRevision = status == InstanceStatus.Finished ? (long?)1 : null;
            var terminalAt = terminalRevision.HasValue ? (long?)100 : null;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "Instances" SET "FoundationReference" = {id}, "FoundationTenant" = 'tenant', "FoundationHeader" = {ProjectionHeader},
                    "FoundationParkAt" = {parkedAt}, "FoundationParkRevision" = {parkRevision},
                    "FoundationTerminalRevision" = {terminalRevision}, "FoundationTerminalAt" = {terminalAt} WHERE "Id" = {id}
                """, token);
        }
    }

    private const string ProjectionHeader = """{"Model":"model\u0000suffix\\escape","Definition":"definition","TypeData":"","Labels":[{"Key":"label\u0000key","Value":"value\\escape"}],"EscapedState":false}""";

    private sealed record ActorProjection(InstanceStatus Status, long? EndedAt, long? TerminalRevision, string Header,
        string Type, string Labels, long? ParkAt, string? ParkFault, long? ParkRevision);

    // A pooled connection keeps the level a previous user set. The hosting options set FULL again at every open.
    private static async Task CheckHostingPinsFullSynchronousAsync(string folder, CancellationToken token)
    {
        var options = SqliteEmbeddedHosting.HostingOptions(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(folder, "synchronous.db"), Pooling = true }.ToString());
        await using (var lowered = new KernelDb(options))
        {
            await lowered.Database.OpenConnectionAsync(token);
            await lowered.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 731", token);
            Require(await SynchronousAsync(lowered) == 1, "the fixture lowers the pooled connection to synchronous NORMAL");
        }
        await using var reopened = new KernelDb(options);
        await reopened.Database.OpenConnectionAsync(token);
        Require(await SynchronousAsync(reopened) == 2, "the SQLite hosting options pin synchronous FULL on a reused pooled connection");
        Require(await BusyTimeoutAsync(reopened) == 10, "an asynchronous open restores the short SQLite writer wait");
        await reopened.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout = 731", token);
        await reopened.Database.CloseConnectionAsync();
        reopened.Database.OpenConnection();
        Require(await SynchronousAsync(reopened) == 2 && await BusyTimeoutAsync(reopened) == 10,
            "a synchronous open restores both FULL synchronization and the short SQLite writer wait");
        reopened.Database.CloseConnection();
        SqliteConnection.ClearPool((SqliteConnection)reopened.Database.GetDbConnection());

        Task<long> BusyTimeoutAsync(KernelDb db) =>
            db.Database.SqlQueryRaw<long>("""SELECT timeout AS "Value" FROM pragma_busy_timeout""").SingleAsync(token);

        Task<long> SynchronousAsync(KernelDb db) =>
            db.Database.SqlQueryRaw<long>("""SELECT synchronous AS "Value" FROM pragma_synchronous""").SingleAsync(token);
    }

    private static async Task RefusedAsync<T>(Func<Task> action, string witness, int sqliteCode = TriggerConstraint, string? sqliteMessage = null)
        where T : Exception
    {
        try { await action(); }
        catch (T error) when (error is not SqliteException sqlite || sqlite.SqliteExtendedErrorCode == sqliteCode &&
            (sqliteMessage is null || sqlite.Message.Contains(sqliteMessage, StringComparison.Ordinal)))
        {
            Require(true, witness);
            return;
        }
        throw new InvalidOperationException(witness);
    }

    private static void Require(bool ok, string witness)
    {
        if (!ok) throw new InvalidOperationException(witness);
        Console.WriteLine($"ok {witness}");
    }
}
