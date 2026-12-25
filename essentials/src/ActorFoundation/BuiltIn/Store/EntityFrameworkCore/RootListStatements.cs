using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The writer's actor list statements for one engine: the statement that projects a root's checkpoint row into the list
/// after a statement changed it (EfStore.RootListWriter.cs).
/// </summary>
internal abstract class RootListStatements
{
    internal static RootListStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootListStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootListStatements.Instance
        : throw new NotSupportedException("The root list writer has no statements for this database engine.");

    /// <summary>
    /// Projects the root <paramref name="actor"/>'s checkpoint row through EF's connection. <paramref name="header"/> is the
    /// header the statement wrote, or null when it left the header as it was.
    /// </summary>
    internal abstract Task WriteAsync(KernelDb db, string actor, string? header, CancellationToken token);
}

/// <summary>The PostgreSQL root list writer: one statement over a derived table of actors, with Type and Labels from the host.</summary>
internal sealed class PostgresRootListStatements : RootListStatements
{
    internal static readonly PostgresRootListStatements Instance = new();

    private PostgresRootListStatements() { }

    internal override async Task WriteAsync(KernelDb db, string actor, string? header, CancellationToken token)
    {
        var listed = header is null ? null : ReadRootListHeader(header);
        var rows = JsonSerializer.Serialize(new object?[] { new object?[] { actor, listed?.Type, listed?.Labels, listed?.DefinitionKey, listed?.CorrelationKey } });
        await db.Database.ExecuteSqlRawAsync(RootListRows("""
            (SELECT j.value ->> 0 AS "vId", j.value ->> 1 AS "vType", j.value ->> 2 AS "vLabels",
                decode(j.value ->> 3, 'base64') AS "vDefinitionKey", decode(j.value ->> 4, 'base64') AS "vCorrelationKey"
                FROM json_array_elements({0}::json) AS j(value)) w
            """), [rows], token);
    }

    private const string Clock = "floor(extract(epoch from clock_timestamp()) * 1000)::bigint";

    /// <summary>
    /// The statement that projects the checkpoint rows of the actors in <paramref name="actors"/>, a derived table <c>w</c>
    /// with "vId" and the header's "vType" and "vLabels" (text, null when the statement did not change the header),
    /// "vDefinitionKey" and "vCorrelationKey". The list row follows the Instances row (deleted once retired); the header's
    /// columns are replaced only when it is given.
    /// </summary>
    internal static string RootListRows(string actors) => $"""
        WITH source AS MATERIALIZED (
            SELECT i."Tenant", i."Reference", i."Status",
                i."TerminalAt" AS "EndedAt", i."TerminalRevision",
                i."Retired", w."vType"::jsonb AS "Type", w."vLabels"::jsonb AS "Labels",
                i."ParkAt", CASE WHEN i."ParkAt" IS NOT NULL THEN i."Fault" END AS "ParkFault",
                i."ParkRevision", {ParkResolutionSql("i").Trim()} AS "ParkResolution",
                w."vDefinitionKey" AS "DefinitionKey", w."vCorrelationKey" AS "CorrelationKey"
            FROM {actors} JOIN "elsa_engine_actor" i ON i."Id" = w."vId"
            WHERE i."Reference" IS NOT NULL
        ), retired AS (
            DELETE FROM "elsa_engine_actor_list" l USING source s
            WHERE s."Retired" AND l."Tenant" = s."Tenant" AND l."Reference" = s."Reference"
        )
        INSERT INTO "elsa_engine_actor_list" AS l ("Tenant", "Reference", "Status", "EndedAt", "TerminalRevision", "Type", "Labels",
            "ParkAt", "ParkFault", "ParkRevision", "ParkResolution", "SortAt", "DefinitionKey", "CorrelationKey")
        SELECT s."Tenant", s."Reference", s."Status", s."EndedAt", s."TerminalRevision",
            COALESCE(s."Type", stored."Type"), COALESCE(s."Labels", stored."Labels"),
            s."ParkAt", s."ParkFault", s."ParkRevision", s."ParkResolution", COALESCE(s."EndedAt", stored."SortAt", {Clock}),
            CASE WHEN s."Type" IS NULL THEN stored."DefinitionKey" ELSE s."DefinitionKey" END,
            CASE WHEN s."Type" IS NULL THEN stored."CorrelationKey" ELSE s."CorrelationKey" END
        FROM source s LEFT JOIN "elsa_engine_actor_list" stored ON stored."Tenant" = s."Tenant" AND stored."Reference" = s."Reference"
        WHERE NOT s."Retired"
        ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Status" = excluded."Status", "EndedAt" = excluded."EndedAt",
            "TerminalRevision" = excluded."TerminalRevision", "Type" = excluded."Type",
            "Labels" = excluded."Labels", "ParkAt" = excluded."ParkAt", "ParkFault" = excluded."ParkFault",
            "ParkRevision" = excluded."ParkRevision", "ParkResolution" = excluded."ParkResolution", "SortAt" = excluded."SortAt",
            "DefinitionKey" = excluded."DefinitionKey", "CorrelationKey" = excluded."CorrelationKey"
        WHERE (l."Status", l."EndedAt", l."TerminalRevision", l."Type", l."Labels",
            l."ParkAt", l."ParkFault", l."ParkRevision", l."ParkResolution", l."SortAt", l."DefinitionKey", l."CorrelationKey") IS DISTINCT FROM
            (excluded."Status", excluded."EndedAt", excluded."TerminalRevision", excluded."Type", excluded."Labels",
            excluded."ParkAt", excluded."ParkFault", excluded."ParkRevision", excluded."ParkResolution", excluded."SortAt", excluded."DefinitionKey", excluded."CorrelationKey")
        """;
}

/// <summary>The SQLite root list writer: one command that reads Type and Labels from the header.</summary>
internal sealed class SqliteRootListStatements : RootListStatements
{
    internal static readonly SqliteRootListStatements Instance = new();

    private SqliteRootListStatements() { }

    internal override async Task WriteAsync(KernelDb db, string actor, string? header, CancellationToken token)
    {
        var listed = header is null ? null : ReadRootListHeader(header);
        await db.Database.ExecuteSqlRawAsync(SortedRootListRows,
            [actor, listed is not null, listed?.DefinitionKey!, listed?.CorrelationKey!], token);
    }

    /// <summary>The same for a store that also keeps the sort time, and the keys {2} and {3} of the header when {1} says it was written.</summary>
    private static readonly string SortedRootListRows = ListRows();

    private static string ListRows() => $$"""
        DELETE FROM "elsa_engine_actor_list" WHERE EXISTS (SELECT 1 FROM "elsa_engine_actor" i WHERE i."Id" = {0} AND i."Retired"
            AND i."Tenant" = "elsa_engine_actor_list"."Tenant" AND i."Reference" = "elsa_engine_actor_list"."Reference");
        INSERT INTO "elsa_engine_actor_list" ("Tenant", "Reference", "Status", "EndedAt", "TerminalRevision", "Type", "Labels",
            "ParkAt", "ParkRevision", "ParkFault", "ParkResolution", "SortAt", "DefinitionKey", "CorrelationKey" )
        SELECT i."Tenant", i."Reference", i."Status", i."TerminalAt", i."TerminalRevision",
            i."Header" -> '$.Model', i."Header" -> '$.Labels',
            i."ParkAt", i."ParkRevision", CASE WHEN i."ParkAt" IS NOT NULL THEN i."Fault" END,
            CASE i."ParkClearingKind" WHEN '{{Kinds.Terminate}}' THEN '{{ParkTerminating}}' WHEN '{{Kinds.Delete}}' THEN '{{ParkDeleting}}' END
            {{$$""", COALESCE(i."TerminalAt", {{SqliteCommitDialect.MillisecondClock}}), {2}, {3}"""}}
        FROM "elsa_engine_actor" i WHERE i."Id" = {0} AND i."Reference" IS NOT NULL AND NOT i."Retired"
        ON CONFLICT ("Tenant", "Reference") DO UPDATE SET "Status" = excluded."Status", "EndedAt" = excluded."EndedAt",
            "TerminalRevision" = excluded."TerminalRevision", "Type" = excluded."Type", "Labels" = excluded."Labels",
            "ParkAt" = excluded."ParkAt", "ParkRevision" = excluded."ParkRevision", "ParkFault" = excluded."ParkFault",
            "ParkResolution" = excluded."ParkResolution"
            {{"""
                , "SortAt" = COALESCE(excluded."EndedAt", "SortAt"), "DefinitionKey" = CASE WHEN {1} THEN excluded."DefinitionKey" ELSE "DefinitionKey" END,
                "CorrelationKey" = CASE WHEN {1} THEN excluded."CorrelationKey" ELSE "CorrelationKey" END
                """}}
        WHERE "Status" IS NOT excluded."Status" OR "EndedAt" IS NOT excluded."EndedAt" OR "TerminalRevision" IS NOT excluded."TerminalRevision"
            OR "Type" IS NOT excluded."Type" OR "Labels" IS NOT excluded."Labels"
            OR "ParkAt" IS NOT excluded."ParkAt" OR "ParkRevision" IS NOT excluded."ParkRevision" OR "ParkFault" IS NOT excluded."ParkFault"
            OR "ParkResolution" IS NOT excluded."ParkResolution";
        """;
}
