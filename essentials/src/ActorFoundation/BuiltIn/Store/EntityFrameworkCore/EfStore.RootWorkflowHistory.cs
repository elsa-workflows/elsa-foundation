using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private static int WorkflowHistoryVersion(KernelDb db) => db.UsesRootInlinePromotion ? 2 : 1;

    internal sealed record RootWorkflowHistoryItem(string Reference, InstanceStatus Status, string? Definition, long UpdatedAt);
    internal sealed record RootWorkflowHistoryPage(IReadOnlyList<RootWorkflowHistoryItem> Items, long AsOf);
    private sealed record RootWorkflowHistoryRow(string? Reference, int? Status, string? Header, long? UpdatedAt,
        int? Version, bool TriggerEnabled, int? StoreSchema, int? MessageProtocol, int? JournalCodec, string? DefinitionStamp, long AsOf);

    internal async Task InstallRootWorkflowHistoryAsync(CancellationToken token = default)
    {
        if (!postgres || Engine is not null) throw new NotSupportedException("Qualified workflow history requires PostgreSQL.");
        await using var db = create();
        // The capability rule refuses before any lock or DDL.
        if (!db.SupportsRootWorkflowHistory)
            throw new StoreFormatException("This store profile does not carry workflow history.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        // The install changes definitions of an established store, so it excludes pinned operations as a migration does.
        await RequireStoreVersionsAsync(db, token, db.Database.IsNpgsql() ? FormatLock.Exclusive : FormatLock.Shared);
        await InstallRootWorkflowHistoryUnderFormatFenceAsync(db, token);
        if (db.Database.IsNpgsql()) await StoreFormatLock.IncrementGenerationAsync(db, token);
        await transaction.CommitAsync(token);
    }

    internal static async Task InstallRootWorkflowHistoryUnderFormatFenceAsync(KernelDb db, CancellationToken token)
    {
        await RequirePreviewInstallSchemaAsync(db, token);
        await db.Database.ExecuteSqlRawAsync("""
            SELECT pg_advisory_xact_lock(48602345, 1);
            CREATE TABLE IF NOT EXISTS "FoundationWorkflowHistoryFormat" (
                "Singleton" boolean PRIMARY KEY CHECK ("Singleton"), "Version" integer NOT NULL);
            """, token);
        var version = await ReadWorkflowHistoryVersionAsync(db, token);
        var projectionVersion = WorkflowHistoryVersion(db);
        if (version is { } installedVersion)
            await VerifyRootWorkflowHistoryAsync(db, installedVersion, token);
        else
            await RequireRootWorkflowHistorySourceAsync(db, installed: false, token);
        if (version is null)
        {
            // Hold the same root installation lock and publish the format, table and trigger together.
            // Legacy roots have no update time until a qualified checkpoint is observed.
            var firstRevision = db.UsesRootInlinePromotion ? """birth."FirstRevision" """ : "1 ";
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE "FoundationWorkflowHistory" (
                    "Tenant" text COLLATE "C" NOT NULL, "Reference" text COLLATE "C" NOT NULL,
                    "Revision" bigint NOT NULL CHECK ("Revision" > 0), "UpdatedAt" bigint NOT NULL,
                    PRIMARY KEY ("Tenant", "Reference"));
                CREATE INDEX "IX_FoundationWorkflowHistory_Chronology"
                    ON "FoundationWorkflowHistory" ("Tenant", "UpdatedAt" DESC, "Reference");
                /*projector*/
                CREATE FUNCTION kernel_project_root_workflow_history_v1() RETURNS trigger LANGUAGE plpgsql AS $fn$
                BEGIN
                    PERFORM 1 FROM "FoundationWorkflowHistoryFormat" WHERE "Singleton" AND "Version" = /*version*/ FOR SHARE;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Unsupported workflow history projection version' USING ERRCODE = '55000';
                    END IF;
                    INSERT INTO "FoundationWorkflowHistory" AS history ("Tenant", "Reference", "Revision", "UpdatedAt")
                    SELECT birth."Tenant", birth."Reference", NEW."Revision", CASE
                        WHEN NEW."FoundationTerminalRevision" = NEW."Revision" THEN NEW."FoundationTerminalAt"
                        ELSE floor(extract(epoch from clock_timestamp()) * 1000)::bigint END
                    FROM "FoundationRootBirths" birth
                    WHERE birth."Tenant" = NEW."FoundationTenant" AND birth."Reference" = NEW."FoundationReference"
                        AND birth."Actor" = NEW."Id" AND birth."Partition" = NEW."Partition" AND birth."Creation" = 1
                        AND (OLD."FoundationReference" IS NULL AND NEW."Revision" = /*first-revision*/OR
                            OLD."FoundationReference" = NEW."FoundationReference" AND NEW."Revision" = OLD."Revision" + 1
                            AND NEW."FoundationWriteRevision" = NEW."Revision")
                    ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Revision" = excluded."Revision", "UpdatedAt" = excluded."UpdatedAt"
                    WHERE history."Revision" < excluded."Revision";
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Workflow history requires the next qualified root checkpoint' USING ERRCODE = '23514';
                    END IF;
                    RETURN NULL;
                END
                $fn$;
                CREATE TRIGGER kernel_project_root_workflow_history_v1
                AFTER UPDATE OF "FoundationReference", "Revision" ON "Instances"
                FOR EACH ROW WHEN (NEW."FoundationReference" IS NOT NULL AND NOT NEW."Retired" AND (
                    OLD."FoundationReference" IS DISTINCT FROM NEW."FoundationReference" OR
                    OLD."Revision" IS DISTINCT FROM NEW."Revision"))
                EXECUTE FUNCTION kernel_project_root_workflow_history_v1();
                /*end-projector*/
                INSERT INTO "FoundationWorkflowHistoryFormat" ("Singleton", "Version") VALUES (true, /*version*/);
                """.Replace("/*version*/", projectionVersion.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
                .Replace("/*first-revision*/", firstRevision, StringComparison.Ordinal)
                // Where the writer keeps the history (EfStore.RootListWriter.cs), no trigger projects it.
                .Pipe(sql => WritesRootList(db) ? System.Text.RegularExpressions.Regex.Replace(sql, @"/\*projector\*/.*?/\*end-projector\*/", "",
                    System.Text.RegularExpressions.RegexOptions.Singleline) : sql), token);
            if (db.UsesRootTerminalOutput)
                await db.Database.ExecuteSqlRawAsync(PostgresRootTerminalOutputDefinition, token);
            if (db.UsesRootAssignmentCapture) await InstallPostgresAssignmentsAsync(db, token);
            if (db.UsesRootSequencedJournal)
                await db.Database.ExecuteSqlRawAsync(PostgresSequencedJournal, token);
            if (db.UsesRootPlayback)
                await db.Database.ExecuteSqlRawAsync(PostgresPlaybackDefinitions(db.UsesRootPlaybackDescendants), token);
        }
    }

    internal static async Task<bool> VerifyInstalledShippedRootAsync(KernelDb db, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await LockCompatibleStoreFormatAsync(db, token);
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('"FoundationWorkflowHistoryFormat"') IS NOT NULL AS "Value"
            """).SingleAsync(token)) return false;

        await RequirePreviewInstallSchemaAsync(db, token);
        var version = await ReadWorkflowHistoryVersionAsync(db, token)
            ?? throw new StoreFormatException("The shipped workflow history format marker is missing.");
        await VerifyRootWorkflowHistoryAsync(db, version, token, verifyActorList: true);
        await PostgresRootAdmission.VerifyInstalledShippedRootAsync(db, token);
        // The catalog comparisons rendered transient definitions. Leave the installed store untouched.
        await transaction.RollbackAsync(token);
        await PostgresRootAdmission.RequirePublicEventHostAsync(db, db.PublicEventHost, token);
        return true;
    }

    private static Task<int?> ReadWorkflowHistoryVersionAsync(KernelDb db, CancellationToken token) =>
        db.Database.SqlQueryRaw<int?>("""
            SELECT "Version" AS "Value" FROM "FoundationWorkflowHistoryFormat" WHERE "Singleton"
            """).SingleOrDefaultAsync(token);

    private static async Task VerifyRootWorkflowHistoryAsync(KernelDb db, int version, CancellationToken token, bool verifyActorList = false)
    {
        RequireHistoryVersion(version, WorkflowHistoryVersion(db));
        await RequireRootWorkflowHistorySourceAsync(db, installed: true, token, verifyActorList);
        if (db.UsesRootTerminalOutput) await RequirePostgresRootTerminalOutputSchemaAsync(db, token);
        if (db.UsesRootAssignmentCapture) await RequirePostgresAssignmentSchemaAsync(db, token);
        if (db.UsesRootSequencedJournal) await RequirePostgresSequencedJournalAsync(db, token);
        if (db.UsesRootPlayback) await RequirePostgresPlaybackAsync(db, token);
    }

    private static async Task RequireRootWorkflowHistorySourceAsync(KernelDb db, bool installed, CancellationToken token,
        bool verifyActorList = false)
    {
        // A replica also reads Park metadata through the actor list. History's own install only requires its projector.
        var projection = ActorListProjection.Of(db);
        var required = installed ? projection.WorkflowHistoryTriggers : projection.SourceTriggers;
        if (verifyActorList) required = required.Union(projection.ListTriggers).ToArray();
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT to_regclass('"FoundationActorList"') IS NOT NULL
                AND (NOT {installed} OR to_regclass('"FoundationWorkflowHistory"') IS NOT NULL)
                AND EXISTS (
                    SELECT 1 FROM pg_catalog.pg_trigger source
                    JOIN pg_catalog.pg_class relation ON relation.oid = source.tgrelid
                    JOIN pg_catalog.pg_proc installed ON installed.oid = source.tgfoid
                        AND installed.pronamespace = relation.relnamespace AND installed.proname = source.tgname
                    WHERE source.tgrelid = to_regclass('"Instances"')
                        AND source.tgname::text = ANY({required}) AND source.tgenabled IN ('O', 'A')
                    GROUP BY source.tgrelid HAVING count(*) = {required.Length}
                ) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("The installed workflow history source or one of its projection triggers is incomplete.");
    }

    internal async Task<RootWorkflowHistoryPage> ReadRootWorkflowHistoryAsync(string tenant, string type, string? definition,
        int? status, long? from, long? to, long? afterTime, string? afterRef, int limit, CancellationToken token)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified workflow history requires the local store.");
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        await using var db = create();
        if (!postgres && db.UsesSqliteRootRuntime)
            return await ReadSqliteRootWorkflowHistoryAsync(db, tenant, type, definition, status, from, to, afterTime, afterRef, limit, token);
        if (!postgres) throw new NotSupportedException("Qualified workflow history requires PostgreSQL or a shipped SQLite root store.");
        if (!db.SupportsRootWorkflowHistory)
            throw new StoreFormatException("This store profile does not carry workflow history.");
        var expected = db.RequiredFormat;
        var projectionVersion = WorkflowHistoryVersion(db);
        var projection = ActorListProjection.Of(db);
        var triggers = projection.WorkflowHistoryTriggers;
        // On a qualified list the reader binds the list, the marker and the history format to the history table's schema,
        // as the list reader binds its own dependencies, so a relation earlier on the search path is refused. In every mode
        // the filters are encoded here with the projector's transform, so the read resolves no function through the search path.
        var bound = projection.Qualified;
        var encodedType = EncodeListFilter(DurableKeyJson.Write(type));
        var encodedDefinition = definition is null ? null : EncodeListFilter(DurableKeyJson.Write(new KeyValuePair<string, string>("definition", definition)));
        List<RootWorkflowHistoryRow> rows;
        try
        {
            rows = await db.Database.SqlQuery<RootWorkflowHistoryRow>(StoreDefinitionsRevision.AddPostgresStamp($"""
                WITH kernel AS (
                    SELECT "StoreSchema", "MessageProtocol", "JournalCodec" FROM "KernelStoreVersions" WHERE "Id" = {StoreVersionEntity.MarkerId}
                ), format AS (
                    SELECT "Version" FROM "FoundationWorkflowHistoryFormat" WHERE "Singleton"
                ), readiness AS (
                    -- A renamed source can still serve its projection until a canonical source replaces it.
                    SELECT EXISTS (
                        SELECT 1 FROM pg_catalog.pg_trigger source
                        JOIN pg_catalog.pg_class relation ON relation.oid = source.tgrelid
                        JOIN pg_catalog.pg_proc installed ON installed.oid = source.tgfoid
                            AND installed.pronamespace = relation.relnamespace AND installed.proname = source.tgname
                        WHERE relation.relnamespace = (SELECT relnamespace FROM pg_catalog.pg_class
                                WHERE oid = to_regclass('"FoundationWorkflowHistory"'))
                            AND (to_regclass('"Instances"') IS NULL OR source.tgrelid = to_regclass('"Instances"'))
                            AND source.tgname::text = ANY({triggers}) AND source.tgenabled IN ('O', 'A')
                            AND (NOT {bound} OR 3 = (
                                SELECT count(*) FROM pg_catalog.pg_class dependency
                                WHERE dependency.relnamespace = relation.relnamespace AND dependency.oid IN (
                                    to_regclass('"FoundationActorList"'), to_regclass('"KernelStoreVersions"'),
                                    to_regclass('"FoundationWorkflowHistoryFormat"'))))
                        GROUP BY source.tgrelid HAVING count(*) = {triggers.Length}
                    ) AS "TriggerEnabled"
                ), page AS (
                    SELECT l."Reference", l."Status", l."Header", h."UpdatedAt"
                    FROM "FoundationWorkflowHistory" h JOIN "FoundationActorList" l USING ("Tenant", "Reference")
                    WHERE h."Tenant" = {tenant} AND (SELECT "TriggerEnabled" FROM readiness)
                        AND EXISTS (SELECT 1 FROM format WHERE "Version" = {projectionVersion})
                        AND EXISTS (SELECT 1 FROM kernel WHERE "StoreSchema" = {expected.StoreSchema}
                            AND "MessageProtocol" = {expected.MessageProtocol} AND "JournalCodec" = {expected.JournalCodec})
                        AND l."Type" = {encodedType}::jsonb
                        AND ({encodedDefinition}::text IS NULL OR EXISTS (SELECT 1 FROM jsonb_array_elements(l."Labels") label(entry)
                            WHERE label.entry = {encodedDefinition}::jsonb))
                        AND ({status}::integer IS NULL OR l."Status" = {status})
                        AND ({from}::bigint IS NULL OR h."UpdatedAt" >= {from})
                        AND ({to}::bigint IS NULL OR h."UpdatedAt" <= {to})
                        AND ({afterTime}::bigint IS NULL OR h."UpdatedAt" < {afterTime} OR
                            h."UpdatedAt" = {afterTime} AND h."Reference" > {afterRef})
                    ORDER BY h."UpdatedAt" DESC, h."Reference" LIMIT {limit}
                )
                SELECT page.*, kernel.*, /*definitions-stamp*/ AS "DefinitionStamp", (SELECT "Version" FROM format) AS "Version",
                    (SELECT "TriggerEnabled" FROM readiness) AS "TriggerEnabled",
                    floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
                FROM (VALUES (1)) stamp(id) LEFT JOIN page ON true LEFT JOIN kernel ON true
                ORDER BY page."UpdatedAt" DESC, page."Reference" COLLATE "C"
                """)).ToListAsync(token);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedFunction)
        {
            throw new StoreFormatException("The qualified workflow history projection is missing.", error);
        }
        var first = rows[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec, first.DefinitionStamp);
        RequireHistoryVersion(first.Version, projectionVersion);
        if (!first.TriggerEnabled) throw new StoreFormatException("The workflow history source or one of its projection triggers is missing or disabled.");
        var items = rows.Where(row => row.Reference is not null).Select(row =>
        {
            var definition = DurableKeyJson.Read<RootHeader>(row.Header!).Labels.FirstOrDefault(label => label.Key == "definition").Value;
            return new RootWorkflowHistoryItem(row.Reference!, (InstanceStatus)row.Status!.Value, definition, row.UpdatedAt!.Value);
        }).ToArray();
        return new(items, first.AsOf);
    }

    private static void RequireHistoryVersion(int? version, int expected)
    {
        if (version != expected)
            throw new StoreFormatException($"Unsupported workflow history projection version. Stored {version?.ToString() ?? "missing"}. This build reads {expected}.");
    }
}
