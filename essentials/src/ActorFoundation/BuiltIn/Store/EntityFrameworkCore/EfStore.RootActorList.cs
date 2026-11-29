using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RootListItem(string Reference, string Type, InstanceStatus Status, long? EndedAt, long? TerminalRevision, bool SupportsSelection,
        string TypeData, IReadOnlyDictionary<string, string> Labels, long? ParkAt, string? ParkFault)
    {
        internal long? ParkRevision { get; init; }
        internal string? ParkResolution { get; init; }
        internal string? ParentReference { get; init; }
        internal bool TerminalOutputAbsent { get; init; }
    }
    internal sealed record RootListPage(IReadOnlyList<RootListItem> Items, long AsOf);

    private sealed record RootListRow(string? Reference, int? Status, long? EndedAt, long? TerminalRevision, string? Header, long? ParkAt, string? ParkFault, long AsOf, bool SourceReady,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, long? ParkRevision, string? ParkResolution, string? DefinitionStamp, string? ParentReference);
    private sealed record RootPointRow(string? Reference, int? Status, long? EndedAt, long? TerminalRevision, string? Header, long? ParkAt, string? ParkFault, long AsOf, bool SourceReady,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, long? ParkRevision, string? ParkResolution, string? DefinitionStamp, string? ParentReference, bool TerminalOutputAbsent);

    internal static async Task RequirePreviewInstallSchemaAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('"Instances"') IS NOT NULL AND to_regclass('"Messages"') IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM (VALUES ('"Instances"'), ('"Messages"'), ('"Journal"'), ('"Partitions"'), ('"KernelStoreVersions"'),
                    ('"FoundationRootIssuer"'), ('"FoundationRootBirths"'), ('"FoundationRootReceipts"'),
                    ('"FoundationActorList"'), ('"FoundationWorkflowHistory"'), ('"FoundationWorkflowHistoryFormat"'),
                    ('"FoundationRetentionPolicies"')) expected(name)
                JOIN pg_catalog.pg_class relation ON relation.oid = to_regclass(expected.name)
                JOIN pg_catalog.pg_namespace ns ON ns.oid = relation.relnamespace
                WHERE ns.nspname IS DISTINCT FROM pg_catalog.current_schema()
            ) AS "Value"
            """).SingleAsync(token))
            throw new StoreFormatException("PostgreSQL preview installation requires the store relations in the active schema.");
    }

    // The actor list has one projector. What it projects and which triggers its readers require follow the root
    // capabilities: terminal marks with TerminalSelection, the delete of retired roots with Retirement (format 13 already
    // carries it), Park columns with ParkInspection (kept by the Park metadata trigger), and the v1 projection otherwise.
    private sealed record ActorListProjection(bool TerminalMarks, bool Retires, bool Park, bool ParkRevision, bool ParkResolution)
    {
        private const string CheckpointWriter = "kernel_require_root_checkpoint_writer";
        private const string QualifiedGuard = "kernel_require_root_actor_list_v13";

        internal static ActorListProjection Of(KernelDb db) => new(db.UsesRootTerminalSelection,
            db.UsesRootTerminalSelection || db.UsesRootRetirement, db.UsesRootParkInspection, db.ProjectsRootParkRevision,
            db.UsesRootParkInspection && db.UsesRootParkedOperators);

        // A qualified projector writes through its trigger's schema and has a guard that refuses root writes without it.
        internal bool Qualified => TerminalMarks || Retires;
        private string Projector => Qualified ? "kernel_project_root_actor_list_v13" : "kernel_project_root_actor_list";
        // A schema-bound list encodes read filters locally and requires the list and marker in the trigger's schema.
        internal bool SchemaBound => Qualified || Park;
        // The triggers that keep the actor's own row: the checkpoint writer guard and the projector.
        internal string[] SourceTriggers => Qualified ? [CheckpointWriter, QualifiedGuard, Projector] : [CheckpointWriter, Projector];
        internal string[] ListTriggers => Park ? [.. SourceTriggers, "kernel_project_root_park_metadata"] : SourceTriggers;
        internal string[] WorkflowHistoryTriggers => [.. SourceTriggers, "kernel_project_root_workflow_history_v1"];
        internal string TerminalMarkColumn => TerminalMarks ? """l."TerminalRevision" """ : "NULL::bigint";
        internal string ParkAtColumn => Park ? """l."ParkAt" """ : "NULL::bigint";
        internal string ParkFaultColumn => Park ? """l."ParkFault" """ : "NULL::text";
        internal string ParkRevisionColumn => ParkRevision ? """l."ParkRevision" """ : "NULL::bigint";
        internal string ParkResolutionColumn => ParkResolution ? """l."ParkResolution" """ : "NULL::text";

        internal string InstallSql => FilterSql + (Qualified ? "" : PlainProjectorSql) + TableSql
            .Replace("/*plain-projection*/", Qualified ? "" : PlainProjectionSql, StringComparison.Ordinal) + (Qualified ? QualifiedProjectorSql : "");

        private const string FilterSql = """
            -- Keep the original header for decoding in .NET. PostgreSQL jsonb cannot represent a NUL.
            -- Escape both NUL and literal backslashes injectively before using jsonb for comparisons.
            -- The scanner consumes complete JSON escapes, including a backslash paired with another.
            CREATE OR REPLACE FUNCTION kernel_actor_list_filter(source_json text) RETURNS jsonb LANGUAGE sql IMMUTABLE STRICT AS $fn$
                SELECT string_agg(CASE token[1]
                    WHEN $s$\\$s$ THEN $s$\\\\$s$
                    WHEN $s$\u0000$s$ THEN $s$\\u0000$s$
                    ELSE token[1] END, '' ORDER BY ordinality)::jsonb
                FROM regexp_matches(source_json, $pattern$[^\\]+|\\(?:u0000|.)$pattern$, 'g') WITH ORDINALITY AS parts(token, ordinality);
            $fn$;

            """;

        // The root checkpoint is already protected by the owning transaction's fence. Materialize
        // only changed public metadata, including silent turns, before that transaction commits.
        private const string PlainProjectorSql = """
            CREATE OR REPLACE FUNCTION kernel_project_root_actor_list() RETURNS trigger LANGUAGE plpgsql AS $fn$
            DECLARE filter jsonb := kernel_actor_list_filter(NEW."FoundationHeader");
            BEGIN
                INSERT INTO "FoundationActorList" ("Tenant", "Reference", "Status", "EndedAt", "Header", "Type", "Labels")
                VALUES (NEW."FoundationTenant", NEW."FoundationReference", NEW."Status", NEW."FoundationTerminalAt",
                    NEW."FoundationHeader", filter->'Model', filter->'Labels')
                ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Status" = excluded."Status", "EndedAt" = excluded."EndedAt",
                    "Header" = excluded."Header", "Type" = excluded."Type", "Labels" = excluded."Labels";
                RETURN NEW;
            END
            $fn$;

            """;

        private const string TableSql = """
            DO $install$
            BEGIN
                IF to_regclass('"FoundationActorList"') IS NOT NULL THEN RETURN; END IF;

                CREATE TABLE "FoundationActorList" (
                    "Tenant" text COLLATE "C" NOT NULL, "Reference" text COLLATE "C" NOT NULL,
                    "Status" integer NOT NULL, "EndedAt" bigint, "Header" text NOT NULL,
                    "Type" jsonb NOT NULL, "Labels" jsonb NOT NULL,
                    PRIMARY KEY ("Tenant", "Reference"));
                /*plain-projection*/
            END
            $install$;

            """;

        private const string PlainProjectionSql = """
                CREATE TRIGGER kernel_project_root_actor_list AFTER UPDATE OF "FoundationHeader", "Status", "FoundationTerminalAt"
                ON "Instances" FOR EACH ROW WHEN (NEW."FoundationReference" IS NOT NULL AND (
                    OLD."FoundationReference" IS DISTINCT FROM NEW."FoundationReference" OR
                    OLD."FoundationHeader" IS DISTINCT FROM NEW."FoundationHeader" OR
                    OLD."Status" IS DISTINCT FROM NEW."Status" OR OLD."FoundationTerminalAt" IS DISTINCT FROM NEW."FoundationTerminalAt"))
                EXECUTE FUNCTION kernel_project_root_actor_list();

                -- Trigger installation excludes concurrent checkpoint writes until installation commits.
                -- Backfill earlier previews from public metadata alone, once per database.
                INSERT INTO "FoundationActorList" ("Tenant", "Reference", "Status", "EndedAt", "Header", "Type", "Labels")
                SELECT i."FoundationTenant", i."FoundationReference", i."Status", i."FoundationTerminalAt", i."FoundationHeader",
                    f.header->'Model', f.header->'Labels'
                FROM "Instances" i CROSS JOIN LATERAL (SELECT kernel_actor_list_filter(i."FoundationHeader") AS header) f
                WHERE i."FoundationReference" IS NOT NULL AND NOT i."Retired";
            """;

        // The qualified projector resolves the list through the trigger's schema and resynchronizes the list on every install.
        private string QualifiedProjectorSql
        {
            get
            {
                var addMark = TerminalMarks ? """ALTER TABLE "FoundationActorList" ADD COLUMN IF NOT EXISTS "TerminalRevision" bigint;""" : "";
                var retire = Retires ? """
                    IF NEW."Retired" THEN
                        EXECUTE format('DELETE FROM %I."FoundationActorList" WHERE "Tenant" = $1 AND "Reference" = $2', TG_TABLE_SCHEMA)
                            USING NEW."FoundationTenant", NEW."FoundationReference";
                        RETURN NEW;
                    END IF;
                    """ : "";
                var mark = TerminalMarks ? """ "TerminalRevision",""" : "";
                var header = TerminalMarks ? "$6" : "$5";
                var markValue = TerminalMarks ? " $5," : "";
                var markSource = TerminalMarks ? """ NEW."FoundationTerminalRevision",""" : "";
                var markBackfill = TerminalMarks ? """ i."FoundationTerminalRevision",""" : "";
                var markUpdate = TerminalMarks ? """ "TerminalRevision" = excluded."TerminalRevision",""" : "";
                var markOld = TerminalMarks ? """ p."TerminalRevision",""" : "";
                var markNew = TerminalMarks ? """ excluded."TerminalRevision",""" : "";
                var columns = """ "FoundationHeader", "Status", "FoundationTerminalAt" """ +
                    (TerminalMarks ? """, "FoundationTerminalRevision" """ : "") + (Retires ? """, "Retired" """ : "");
                var changed = (TerminalMarks ? """ OR OLD."FoundationTerminalRevision" IS DISTINCT FROM NEW."FoundationTerminalRevision" """ : "") +
                    (Retires ? """ OR OLD."Retired" IS DISTINCT FROM NEW."Retired" """ : "");
                return $$"""
                    {{addMark}}
                    DROP TRIGGER IF EXISTS kernel_project_root_actor_list ON "Instances";

                    CREATE OR REPLACE FUNCTION {{Projector}}() RETURNS trigger LANGUAGE plpgsql AS $fn$
                    BEGIN
                    {{retire}}
                        EXECUTE format($project$
                            INSERT INTO %1$I."FoundationActorList" ("Tenant", "Reference", "Status", "EndedAt",{{mark}} "Header", "Type", "Labels")
                            SELECT $1, $2, $3, $4,{{markValue}} {{header}}, f.header->'Model', f.header->'Labels'
                            FROM %1$I.kernel_actor_list_filter({{header}}) f(header)
                            ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Status" = excluded."Status", "EndedAt" = excluded."EndedAt",
                               {{markUpdate}} "Header" = excluded."Header",
                                "Type" = excluded."Type", "Labels" = excluded."Labels"
                            $project$, TG_TABLE_SCHEMA)
                            USING NEW."FoundationTenant", NEW."FoundationReference", NEW."Status", NEW."FoundationTerminalAt",
                               {{markSource}} NEW."FoundationHeader";
                        RETURN NEW;
                    END
                    $fn$;
                    CREATE OR REPLACE TRIGGER {{Projector}}
                    AFTER UPDATE OF {{columns}}
                    ON "Instances" FOR EACH ROW WHEN (NEW."FoundationReference" IS NOT NULL AND (
                        OLD."FoundationReference" IS DISTINCT FROM NEW."FoundationReference" OR
                        OLD."FoundationHeader" IS DISTINCT FROM NEW."FoundationHeader" OR
                        OLD."Status" IS DISTINCT FROM NEW."Status" OR
                        OLD."FoundationTerminalAt" IS DISTINCT FROM NEW."FoundationTerminalAt"{{changed}}))
                    EXECUTE FUNCTION {{Projector}}();

                    CREATE OR REPLACE FUNCTION {{QualifiedGuard}}() RETURNS trigger LANGUAGE plpgsql AS $fn$
                    BEGIN
                        IF NOT EXISTS (
                            SELECT 1 FROM pg_catalog.pg_trigger t
                            JOIN pg_catalog.pg_proc f ON f.oid = t.tgfoid
                            JOIN pg_catalog.pg_class rel ON rel.oid = t.tgrelid AND rel.relnamespace = f.pronamespace
                            WHERE t.tgrelid = TG_RELID AND t.tgname = '{{Projector}}' AND
                                f.proname = t.tgname AND t.tgenabled IN ('O', 'A')
                        ) THEN RAISE EXCEPTION 'Required actor projection is absent or disabled' USING ERRCODE = '23514'; END IF;
                        RETURN NEW;
                    END
                    $fn$;
                    CREATE OR REPLACE TRIGGER {{QualifiedGuard}} BEFORE UPDATE ON "Instances"
                    FOR EACH ROW WHEN (NEW."FoundationReference" IS NOT NULL)
                    EXECUTE FUNCTION {{QualifiedGuard}}();

                    DELETE FROM "FoundationActorList" p WHERE NOT EXISTS (
                        SELECT 1 FROM "Instances" i WHERE i."FoundationTenant" = p."Tenant" AND
                            i."FoundationReference" = p."Reference" AND NOT i."Retired");
                    INSERT INTO "FoundationActorList" AS p ("Tenant", "Reference", "Status", "EndedAt",{{mark}} "Header", "Type", "Labels")
                    SELECT i."FoundationTenant", i."FoundationReference", i."Status", i."FoundationTerminalAt",{{markBackfill}}
                        i."FoundationHeader", f.header->'Model', f.header->'Labels'
                    FROM "Instances" i CROSS JOIN LATERAL (SELECT kernel_actor_list_filter(i."FoundationHeader") AS header) f
                    WHERE i."FoundationReference" IS NOT NULL AND NOT i."Retired"
                    ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Status" = excluded."Status", "EndedAt" = excluded."EndedAt",
                       {{markUpdate}} "Header" = excluded."Header",
                        "Type" = excluded."Type", "Labels" = excluded."Labels"
                    WHERE (p."Status", p."EndedAt",{{markOld}} p."Header", p."Type", p."Labels") IS DISTINCT FROM
                        (excluded."Status", excluded."EndedAt",{{markNew}} excluded."Header", excluded."Type", excluded."Labels");
                    """;
            }
        }
    }

    internal static Task InstallRootActorListAsync(KernelDb db, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(ActorListProjection.Of(db).InstallSql, cancellationToken);

    // Seek the child through the birth and the Instances primary key. The physical actor key
    // uses the database default collation; the birth and public references use ordinal text.
    private static string RootChildParentProjection(bool postgres)
    {
        var seekCollation = postgres ? " COLLATE pg_catalog.\"default\"" : "";
        var ordinalMatch = postgres ? "AND child.\"Id\" COLLATE pg_catalog.\"C\" = birth.\"Actor\" " : "";
        return $$"""
        (SELECT parent."Reference" FROM "FoundationRootBirths" birth
            JOIN "Instances" child ON child."Id" = birth."Actor"{{seekCollation}}
                {{ordinalMatch}}AND child."Partition" = birth."Partition"
                AND child."FoundationReference" = birth."Reference" AND child."FoundationTenant" = birth."Tenant"
            JOIN "FoundationRootBirths" parent
                ON parent."Actor" = child."Parent" AND parent."Tenant" = child."FoundationTenant" AND parent."Creation" = 1
            WHERE birth."Reference" = l."Reference" AND birth."Tenant" = l."Tenant")
        """;
    }

    private static FormattableString ActorListQuery(KernelDb db, ActorListProjection projection, FormattableString query,
        bool probeTerminalOutput = false)
    {
        var args = query.GetArguments();
        var triggers = projection.ListTriggers;
        string Parameter(int offset) => FormattableString.Invariant($"{{{args.Length + offset}}}");
        var readiness = $$"""
            EXISTS (
                SELECT 1 FROM pg_catalog.pg_trigger source
                JOIN pg_catalog.pg_class relation ON relation.oid = source.tgrelid
                JOIN pg_catalog.pg_proc installed ON installed.oid = source.tgfoid
                    AND installed.pronamespace = relation.relnamespace AND installed.proname = source.tgname
                WHERE source.tgrelid = to_regclass('"Instances"')
                    AND source.tgname::text = ANY({{Parameter(0)}}) AND source.tgenabled IN ('O', 'A')
                    AND (NOT {{Parameter(1)}} OR 2 = (
                        SELECT count(*) FROM pg_catalog.pg_class dependency
                        WHERE dependency.relnamespace = relation.relnamespace AND dependency.oid IN (
                            to_regclass('"FoundationActorList"'), to_regclass('"KernelStoreVersions"'))))
                GROUP BY source.tgrelid HAVING count(*) = {{Parameter(2)}}
            )
            """;
        var sql = query.Format
            .Replace("/*actor-list-ready*/", readiness, StringComparison.Ordinal)
            .Replace("/*terminal-mark*/", projection.TerminalMarkColumn, StringComparison.Ordinal)
            .Replace("/*park-at*/", projection.ParkAtColumn, StringComparison.Ordinal)
            .Replace("/*park-fault*/", projection.ParkFaultColumn, StringComparison.Ordinal)
            .Replace("/*park-revision*/", projection.ParkRevisionColumn, StringComparison.Ordinal)
            .Replace("/*park-resolution*/", projection.ParkResolutionColumn, StringComparison.Ordinal)
            .Replace("/*parent*/", db.UsesRootChildren ? RootChildParentProjection(postgres: true) : "NULL::text", StringComparison.Ordinal)
            .Replace("/*terminal-output-absent*/", probeTerminalOutput ? PostgresTerminalOutputAbsent : "false", StringComparison.Ordinal)
            .Replace("/*filter*/", projection.SchemaBound ? "" : "kernel_actor_list_filter", StringComparison.Ordinal)
            .Replace("/*filter-cast*/", projection.SchemaBound ? "::jsonb" : "", StringComparison.Ordinal);
        return FormattableStringFactory.Create(StoreDefinitionsRevision.AddPostgresStampSql(sql), [.. args, triggers, projection.SchemaBound, triggers.Length]);
    }

    // Apply the same complete-escape transform as the projector. List parameters can then be
    // cast to jsonb directly, without resolving a function through the client's search path.
    private static string EncodeListFilter(string json) => Regex.Replace(json, """\\(?:u0000|.)""", match => match.Value switch
    {
        """\u0000""" => """\\u0000""",
        """\\""" => """\\\\""",
        _ => match.Value
    }, RegexOptions.CultureInvariant);

    internal async Task<(RootListItem Item, long AsOf)?> ReadRootActorAsync(string tenant, string reference,
        CancellationToken cancellationToken, bool probeTerminalOutput = false)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified root actor reads require the local store.");
        await using var db = create();
        if (!postgres && db.UsesSqliteRootRuntime) return await ReadSqliteRootActorAsync(db, tenant, reference, cancellationToken);
        if (!postgres) throw new NotSupportedException("Qualified root actor reads require PostgreSQL or a shipped SQLite root store.");
        var expected = db.RequiredFormat;
        var projection = ActorListProjection.Of(db);
        var capturePresence = probeTerminalOutput && db.UsesRootTerminalOutput && projection.TerminalMarks;
        RootPointRow row;
        try
        {
            row = await db.Database.SqlQuery<RootPointRow>(ActorListQuery(db, projection, $"""
                SELECT l."Reference", l."Status", l."EndedAt", /*terminal-mark*/ AS "TerminalRevision", l."Header", /*park-at*/ AS "ParkAt", /*park-fault*/ AS "ParkFault",
                    /*park-revision*/ AS "ParkRevision", /*park-resolution*/ AS "ParkResolution", /*parent*/ AS "ParentReference",
                    kernel."StoreSchema", kernel."MessageProtocol", kernel."JournalCodec", /*definitions-stamp*/ AS "DefinitionStamp",
                    floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf",
                    /*actor-list-ready*/ AS "SourceReady", /*terminal-output-absent*/ AS "TerminalOutputAbsent"
                FROM (VALUES (1)) stamp(id)
                LEFT JOIN "KernelStoreVersions" kernel ON kernel."Id" = {StoreVersionEntity.MarkerId}
                LEFT JOIN "FoundationActorList" l ON l."Tenant" = {tenant} AND l."Reference" = {reference}
                    AND kernel."StoreSchema" = {expected.StoreSchema} AND kernel."MessageProtocol" = {expected.MessageProtocol}
                    AND kernel."JournalCodec" = {expected.JournalCodec}
                """, capturePresence)).SingleAsync(cancellationToken);
        }
        catch (PostgresException) when (capturePresence && !cancellationToken.IsCancellationRequested)
        {
            // The ordinary actor read still gives its usual result when the optional output source is unreadable.
            return await ReadRootActorAsync(tenant, reference, cancellationToken);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            throw new StoreFormatException("The root actor projection has an unreadable schema.", error);
        }
        catch (PostgresException error) when (error.SqlState.StartsWith("42", StringComparison.Ordinal) &&
            error.SqlState != PostgresErrorCodes.InsufficientPrivilege)
        {
            // PostgreSQL may reject a changed schema during query analysis, before evaluating the marker join.
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
        RequireSnapshotFormat(db, row.StoreSchema, row.MessageProtocol, row.JournalCodec, row.DefinitionStamp);
        RequireRootActorListSource(row.SourceReady);
        return row.Reference is null ? null : (ToRootListItem(row.Reference, row.Status!.Value, row.EndedAt, row.TerminalRevision,
            row.Header!, projection.TerminalMarks, row.ParkAt, row.ParkFault, row.ParkRevision, row.ParkResolution)
            with { ParentReference = row.ParentReference, TerminalOutputAbsent = row.TerminalOutputAbsent }, row.AsOf);
    }

    internal async Task<RootListPage> ReadRootActorListAsync(string tenant, string after, string? type, int? status,
        KeyValuePair<string, string>[] labels, long? endedBefore, bool? parked, int limit, CancellationToken cancellationToken)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified root actor lists require the local store.");
        await using var db = create();
        if (!postgres && db.UsesSqliteRootRuntime)
            return await ReadSqliteRootActorListAsync(db, tenant, after, type, status, labels, endedBefore, parked, limit, cancellationToken);
        if (!postgres) throw new NotSupportedException("Qualified root actor lists require PostgreSQL or a shipped SQLite root store.");
        var expected = db.RequiredFormat;
        var projection = ActorListProjection.Of(db);
        var encodedType = type is null ? null : DurableKeyJson.Write(type);
        var encodedLabels = DurableKeyJson.Write(labels);
        if (projection.SchemaBound)
        {
            encodedType = encodedType is null ? null : EncodeListFilter(encodedType);
            encodedLabels = EncodeListFilter(encodedLabels);
        }
        List<RootListRow> rows;
        try
        {
            rows = await db.Database.SqlQuery<RootListRow>(ActorListQuery(db, projection, $"""
                WITH marker AS (
                    SELECT "StoreSchema", "MessageProtocol", "JournalCodec"
                    FROM "KernelStoreVersions" WHERE "Id" = {StoreVersionEntity.MarkerId}
                ), readiness AS (
                    SELECT /*actor-list-ready*/ AS "SourceReady"
                ), page AS (
                    SELECT l."Reference", l."Status", l."EndedAt", /*terminal-mark*/ AS "TerminalRevision", l."Header", /*park-at*/ AS "ParkAt", /*park-fault*/ AS "ParkFault",
                        /*park-revision*/ AS "ParkRevision", /*park-resolution*/ AS "ParkResolution", /*parent*/ AS "ParentReference"
                    FROM "FoundationActorList" l
                    WHERE l."Tenant" = {tenant} AND l."Reference" > {after}
                        AND (SELECT "SourceReady" FROM readiness)
                        AND EXISTS (SELECT 1 FROM marker WHERE "StoreSchema" = {expected.StoreSchema}
                            AND "MessageProtocol" = {expected.MessageProtocol} AND "JournalCodec" = {expected.JournalCodec})
                        AND ({encodedType}::text IS NULL OR l."Type" = /*filter*/({encodedType}::text)/*filter-cast*/)
                        AND ({status}::integer IS NULL OR l."Status" = {status}::integer)
                        AND ({endedBefore}::bigint IS NULL OR l."EndedAt" < {endedBefore}::bigint)
                        AND ({parked}::boolean IS NULL OR (/*park-at*/ IS NOT NULL) = {parked}::boolean)
                        AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(/*filter*/({encodedLabels})/*filter-cast*/) criterion(entry)
                            WHERE NOT EXISTS (SELECT 1 FROM jsonb_array_elements(l."Labels") label(entry) WHERE label.entry = criterion.entry))
                    ORDER BY l."Reference" LIMIT {limit}
                )
                SELECT page."Reference", page."Status", page."EndedAt", page."TerminalRevision", page."Header", page."ParkAt", page."ParkFault",
                    page."ParkRevision", page."ParkResolution", page."ParentReference",
                    marker."StoreSchema", marker."MessageProtocol", marker."JournalCodec", /*definitions-stamp*/ AS "DefinitionStamp",
                    (SELECT "SourceReady" FROM readiness) AS "SourceReady",
                    floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
                FROM (VALUES (1)) stamp(id) LEFT JOIN page ON true LEFT JOIN marker ON true
                ORDER BY page."Reference" COLLATE "C"
                """)).ToListAsync(cancellationToken);
        }
        catch (PostgresException error) when (error.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            throw new StoreFormatException("The root list has an unreadable schema.", error);
        }
        catch (PostgresException error) when (error.SqlState.StartsWith("42", StringComparison.Ordinal) &&
            error.SqlState != PostgresErrorCodes.InsufficientPrivilege)
        {
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
        var first = rows[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec, first.DefinitionStamp);
        RequireRootActorListSource(first.SourceReady);
        var items = rows.Where(row => row.Reference is not null).Select(row => ToRootListItem(row.Reference!, row.Status!.Value, row.EndedAt,
            row.TerminalRevision, row.Header!, projection.TerminalMarks, row.ParkAt, row.ParkFault, row.ParkRevision, row.ParkResolution)
            with { ParentReference = row.ParentReference }).ToArray();
        return new(items, first.AsOf);
    }

    private static void RequireRootActorListSource(bool ready)
    {
        if (!ready) throw new StoreFormatException("The root actor projection source or a required trigger is missing or disabled.");
    }

    private static RootListItem ToRootListItem(string reference, int status, long? endedAt, long? terminalRevision, string encodedHeader, bool qualified, long? parkAt, string? parkFault,
        long? parkRevision, string? parkResolution)
    {
        // A parked root is Faulted but has not ended: its Park commit writes no terminal mark.
        if (qualified && ((InstanceStatus)status == InstanceStatus.Running || parkAt is not null
            ? endedAt is not null || terminalRevision is not null
            : endedAt is null || terminalRevision is not > 0))
            throw new StoreFormatException("The actor list terminal mark is incomplete.");
        if (parkAt is not null ? parkAt <= 0 || status != (int)InstanceStatus.Faulted || parkFault is null || parkRevision <= 0 : parkFault is not null || parkRevision is not null)
            throw new StoreFormatException("The actor list Park mark is incomplete.");
        if (parkResolution is not null && (parkResolution is not (ParkTerminating or ParkDeleting) || parkAt is null || parkRevision is not > 0))
            throw new StoreFormatException("The actor list Park resolution is invalid.");
        var header = DurableKeyJson.Read<RootHeader>(encodedHeader);
        return new(reference, header.Model, (InstanceStatus)status, endedAt, terminalRevision, qualified, header.TypeData,
            header.Labels.ToDictionary(StringComparer.Ordinal), parkAt, parkFault is null ? null : DurableKeyJson.Read<string>(parkFault))
            { ParkRevision = parkRevision, ParkResolution = parkResolution };
    }
}
