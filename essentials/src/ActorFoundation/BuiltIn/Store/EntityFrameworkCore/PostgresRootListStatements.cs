using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>The PostgreSQL statement that lists the workflows that one shared statement starts.</summary>
internal static class PostgresRootListStatements
{
    private const string Clock = "floor(extract(epoch from clock_timestamp()) * 1000)::bigint";

    /// <summary>
    /// The statement that projects the checkpoint rows of the actors in <paramref name="actors"/>, a derived table <c>w</c>
    /// with "vId" and the header's "vType" and "vLabels" (text, null when the statement did not change the header),
    /// "vDefinitionKey" and "vCorrelationKey". The header's columns are replaced only when it is given.
    /// </summary>
    internal static string RootListRows(string actors) => $"""
        WITH source AS MATERIALIZED (
            SELECT i."Tenant", i."Reference", i."Status",
                i."TerminalAt" AS "EndedAt", i."TerminalRevision",
                w."vType"::jsonb AS "Type", w."vLabels"::jsonb AS "Labels",
                i."ParkAt", CASE WHEN i."ParkAt" IS NOT NULL THEN i."Fault" END AS "ParkFault",
                i."ParkRevision", {ParkResolutionSql("i").Trim()} AS "ParkResolution",
                w."vDefinitionKey" AS "DefinitionKey", w."vCorrelationKey" AS "CorrelationKey"
            FROM {actors} JOIN "elsa_engine_actor" i ON i."Id" = w."vId"
            WHERE i."Reference" IS NOT NULL
        )
        INSERT INTO "elsa_engine_actor_list" AS l ("Tenant", "Reference", "Status", "EndedAt", "TerminalRevision", "Type", "Labels",
            "ParkAt", "ParkFault", "ParkRevision", "ParkResolution", "SortAt", "DefinitionKey", "CorrelationKey")
        SELECT s."Tenant", s."Reference", s."Status", s."EndedAt", s."TerminalRevision",
            COALESCE(s."Type", stored."Type"), COALESCE(s."Labels", stored."Labels"),
            s."ParkAt", s."ParkFault", s."ParkRevision", s."ParkResolution", COALESCE(s."EndedAt", stored."SortAt", {Clock}),
            CASE WHEN s."Type" IS NULL THEN stored."DefinitionKey" ELSE s."DefinitionKey" END,
            CASE WHEN s."Type" IS NULL THEN stored."CorrelationKey" ELSE s."CorrelationKey" END
        FROM source s LEFT JOIN "elsa_engine_actor_list" stored ON stored."Tenant" = s."Tenant" AND stored."Reference" = s."Reference"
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
