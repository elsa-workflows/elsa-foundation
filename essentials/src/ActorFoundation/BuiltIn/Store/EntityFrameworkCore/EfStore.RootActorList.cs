using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RootListItem(string Reference, string Type, InstanceStatus Status, long? EndedAt, long? TerminalRevision, bool SupportsSelection,
        string TypeData, IReadOnlyDictionary<string, string> Labels, long? ParkAt, string? ParkFault)
    {
        internal long? ParkRevision { get; init; }
        internal string? ParkResolution { get; init; }
        internal string? ParentReference { get; init; }
    }
    internal sealed record RootListPage(IReadOnlyList<RootListItem> Items, long AsOf);

    internal sealed record RootListRow(string? Reference, int? Status, long? EndedAt, long? TerminalRevision, string? Header, long? ParkAt, string? ParkFault, long AsOf, bool SourceReady,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, long? ParkRevision, string? ParkResolution, string? DefinitionStamp, string? ParentReference);
    internal sealed record RootPointRow(string? Reference, int? Status, long? EndedAt, long? TerminalRevision, string? Header, long? ParkAt, string? ParkFault, long AsOf, bool SourceReady,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, long? ParkRevision, string? ParkResolution, string? DefinitionStamp, string? ParentReference);

    internal static async Task RequirePreviewInstallSchemaAsync(KernelDb db, CancellationToken token)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('"Instances"') IS NOT NULL AND to_regclass('"Messages"') IS NOT NULL AND NOT EXISTS (
                SELECT 1 FROM (VALUES ('"Instances"'), ('"Messages"'), ('"Journal"'), ('"Partitions"'), ('"KernelStoreVersions"'),
                    ('"FoundationRootIssuer"'), ('"FoundationRootBirths"'), ('"FoundationRootReceipts"'),
                    ('"FoundationActorList"'), ('"FoundationWorkflowHistory"'), ('"FoundationWorkflowHistoryFormat"'),
                    ('"FoundationRetentionPolicies"'), ('"FoundationParkSkippedEvents"')) expected(name)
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
    // Written: the writer keeps the list and history (EfStore.RootListWriter.cs), and only the checkpoint writer guard stays.
    internal sealed record ActorListProjection(bool TerminalMarks, bool Retires, bool Park, bool ParkRevision, bool ParkResolution, bool Written)
    {
        private const string CheckpointWriter = "kernel_require_root_checkpoint_writer";
        private const string QualifiedGuard = "kernel_require_root_actor_list_v13";

        internal static ActorListProjection Of(KernelDb db) => new(db.UsesRootTerminalSelection,
            db.UsesRootTerminalSelection || db.UsesRootRetirement, db.UsesRootParkInspection, db.ProjectsRootParkRevision,
            db.UsesRootParkInspection && db.UsesRootParkedOperators, WritesRootList(db));

        // A qualified projector writes through its trigger's schema and has a guard that refuses root writes without it.
        internal bool Qualified => TerminalMarks || Retires;
        private string Projector => Qualified ? "kernel_project_root_actor_list_v13" : "kernel_project_root_actor_list";
        // A schema-bound list encodes read filters locally and requires the list and marker in the trigger's schema.
        internal bool SchemaBound => Qualified || Park;
        // The triggers that keep the actor's own row: the checkpoint writer guard and the projector.
        internal string[] SourceTriggers => Written ? [CheckpointWriter]
            : Qualified ? [CheckpointWriter, QualifiedGuard, Projector] : [CheckpointWriter, Projector];
        internal string[] ListTriggers => Park && !Written ? [.. SourceTriggers, "kernel_project_root_park_metadata"] : SourceTriggers;
        internal string[] WorkflowHistoryTriggers => Written ? SourceTriggers : [.. SourceTriggers, "kernel_project_root_workflow_history_v1"];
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
                var sql = $$"""
                    {{addMark}}
                    DROP TRIGGER IF EXISTS kernel_project_root_actor_list ON "Instances";

                    /*projectors*/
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
                    /*end-projectors*/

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
                return Written ? Regex.Replace(sql, @"/\*projectors\*/.*?/\*end-projectors\*/", "", RegexOptions.Singleline) : sql;
            }
        }
    }

    internal static Task InstallRootActorListAsync(KernelDb db, CancellationToken cancellationToken) =>
        db.Database.ExecuteSqlRawAsync(ActorListProjection.Of(db).InstallSql, cancellationToken);

    // Reach the listed actor's Instances row through its own birth: both seeks use a primary key. FoundationReference has no
    // index and retired rows stay in Instances, so matching on it would scan every retained run for each listed actor (#6906).
    // On PostgreSQL the birth's actor is "C"-collated; compare it under the Instances key collation too, as LoadRootsAsync does.
    internal static string RootChildParentProjection(bool postgres) => $$"""
        (SELECT p."Reference" FROM "FoundationRootBirths" own
            JOIN "Instances" child ON {{(postgres ? PostgresChildInstanceKey : SqliteChildInstanceKey)}}
                AND child."FoundationReference" = own."Reference" AND child."FoundationTenant" = own."Tenant"
            JOIN "FoundationRootBirths" p ON p."Actor" = child."Parent" AND p."Tenant" = child."FoundationTenant" AND p."Creation" = 1
            WHERE own."Reference" = l."Reference" AND own."Tenant" = l."Tenant")
        """;

    private const string PostgresChildInstanceKey =
        "child.\"Id\" = own.\"Actor\" COLLATE pg_catalog.\"default\" AND child.\"Id\" COLLATE pg_catalog.\"C\" = own.\"Actor\"";

    private const string SqliteChildInstanceKey = "child.\"Id\" = own.\"Actor\"";

    // Apply the same complete-escape transform as the projector. List parameters can then be
    // cast to jsonb directly, without resolving a function through the client's search path.
    internal static string EncodeListFilter(string json) => Regex.Replace(json, """\\(?:u0000|.)""", match => match.Value switch
    {
        """\u0000""" => """\\u0000""",
        """\\""" => """\\\\""",
        _ => match.Value
    }, RegexOptions.CultureInvariant);

    internal async Task<(RootListItem Item, long AsOf)?> ReadRootActorAsync(string tenant, string reference,
        CancellationToken cancellationToken)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified root actor reads require the local store.");
        await using var db = create();
        if (!postgres && db.UsesSqliteRootRuntime)
            return await RootActorStatements.For(db).ReadActorAsync(db, tenant, reference, cancellationToken);
        if (!postgres) throw new NotSupportedException("Qualified root actor reads require PostgreSQL or a shipped SQLite root store.");
        var statements = RootActorStatements.For(db);
        try
        {
            return await statements.ReadActorAsync(db, tenant, reference, cancellationToken);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The root actor projection has an unreadable schema.", error);
        }
        catch (Exception error) when (statements.IsRejectedSchema(error))
        {
            // PostgreSQL may reject a changed schema during query analysis, before evaluating the marker join.
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
    }

    internal async Task<RootListPage> ReadRootActorListAsync(string tenant, string after, string? type, int? status,
        KeyValuePair<string, string>[] labels, long? endedBefore, bool? parked, int limit, CancellationToken cancellationToken)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified root actor lists require the local store.");
        await using var db = create();
        if (!postgres && db.UsesSqliteRootRuntime)
            return await RootActorStatements.For(db).ReadListAsync(db, tenant, after, type, status, labels, endedBefore, parked, limit,
                cancellationToken);
        if (!postgres) throw new NotSupportedException("Qualified root actor lists require PostgreSQL or a shipped SQLite root store.");
        var statements = RootActorStatements.For(db);
        try
        {
            return await statements.ReadListAsync(db, tenant, after, type, status, labels, endedBefore, parked, limit, cancellationToken);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The root list has an unreadable schema.", error);
        }
        catch (Exception error) when (statements.IsRejectedSchema(error))
        {
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
    }

    internal static void RequireRootActorListSource(bool ready)
    {
        if (!ready) throw new StoreFormatException("The root actor projection source or a required trigger is missing or disabled.");
    }

    internal static RootListItem ToRootListItem(string reference, int status, long? endedAt, long? terminalRevision, string encodedHeader, bool qualified, long? parkAt, string? parkFault,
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
