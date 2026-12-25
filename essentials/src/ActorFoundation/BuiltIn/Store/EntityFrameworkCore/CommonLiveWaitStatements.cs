using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootPublicEventLiveWaits;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event live wait statements PostgreSQL and SQLite share: both run the same text. Each engine supplies how it unpacks the proposed waits and the delivery ids, and how it holds a cursor's root.
/// </summary>
internal abstract class CommonLiveWaitStatements : LiveWaitStatements
{
    /// <summary>A query of the proposed waits in the JSON array bound at <paramref name="parameter"/>.</summary>
    private protected abstract string UnpackWaits(string parameter);

    /// <summary>The locking clause that holds a cursor's root instance and subscription until the transaction ends.</summary>
    private protected abstract string ShareWait { get; }

    internal override Task<List<int>> FindAbsentAsync(KernelDb db, string packed,
        CancellationToken token)
    {
        FormattableString query = $"""
            WITH proposed AS (/*waits*/)
            SELECT w."Index" AS "Value" FROM proposed w WHERE NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" s
                WHERE s."Key" = w."Key" AND s."Actor" = w."Actor" AND s."Wait" = w."Wait")
            """;
        return db.Database.SqlQuery<int>(BindProposed(query, packed)).ToListAsync(token);
    }

    internal override Task<int> InsertCursorsAsync(KernelDb db, string tenant, string packed, long retainedFrom, CancellationToken token)
    {
        FormattableString query = $"""
            WITH proposed AS (/*waits*/)
            UPDATE "elsa_engine_subscription" AS s SET "Tenant" = {tenant}, "Registration" = w."Registration", "RetainFrom" = {retainedFrom}, "CatchAfter" = 0,
                "CatchThrough" = (SELECT p."Ordinal" FROM "elsa_engine_event_publication" p
                    WHERE p."Tenant" = {tenant} AND p."Key" = s."Key"
                    ORDER BY p."Ordinal" DESC LIMIT 1)
            FROM proposed w, "elsa_engine_actor" i
            WHERE s."Key" = w."Key" AND s."Actor" = w."Actor" AND s."Wait" = w."Wait"
                AND i."Id" = s."Actor" AND i."Partition" = s."Partition"
                AND s."Registration" IS NULL AND s."Start" IS NULL AND i."Tenant" = {tenant} AND i."Reference" IS NOT NULL
                AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."ParkAt" IS NULL
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(BindProposed(query, packed), token);
    }

    private FormattableString BindProposed(FormattableString query, string packed)
    {
        // JSON reduces the proposed waits to one parameter for either engine. The shape has fields for either step.
        var parameter = "{" + query.ArgumentCount + "}";
        return FormattableStringFactory.Create(query.Format.Replace("/*waits*/", UnpackWaits(parameter), StringComparison.Ordinal),
            [.. query.GetArguments(), packed]);
    }

    internal override Task<Candidate?> FindCatchUpAsync(KernelDb db,
        CancellationToken token) =>
        db.Database.SqlQuery<Candidate>($"""
            SELECT "Tenant", "Key", "Actor", "Wait", "Registration"
            FROM "elsa_engine_subscription" WHERE "CatchThrough" IS NOT NULL
            ORDER BY "Key", "Actor", "Wait" LIMIT 1
            """).SingleOrDefaultAsync(token);

    internal override Task<Position?> ReadPositionAsync(KernelDb db, Candidate candidate, CancellationToken token)
    {
        FormattableString query = $"""
            SELECT b."Reference", i."Partition", s."CatchAfter" AS "After", s."CatchThrough" AS "Through", s."RetainFrom"
            FROM "elsa_engine_subscription" s
            JOIN "elsa_engine_actor" i ON i."Id" = s."Actor" AND i."Partition" = s."Partition"
            JOIN "elsa_engine_root" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                AND b."Tenant" = i."Tenant" AND b."Reference" = i."Reference" AND b."Creation" = 1
            WHERE s."Tenant" = {candidate.Tenant} AND s."Key" = {candidate.Key} AND s."Actor" = {candidate.Actor}
                AND s."Wait" = {candidate.Wait} AND s."Registration" = {candidate.Registration}
                AND s."CatchThrough" IS NOT NULL AND s."Start" IS NULL AND i."Tenant" = s."Tenant"
                AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."ParkAt" IS NULL
            /*lock-wait*/
            """;
        query = FormattableStringFactory.Create(
            query.Format.Replace("/*lock-wait*/", ShareWait, StringComparison.Ordinal), query.GetArguments());
        return db.Database.SqlQuery<Position>(query).SingleOrDefaultAsync(token);
    }

    internal override Task<int> DeleteCursorAsync(KernelDb db, Candidate candidate,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_subscription" SET "Tenant" = NULL, "Registration" = NULL, "RetainFrom" = NULL, "CatchAfter" = NULL, "CatchThrough" = NULL
            WHERE "Key" = {candidate.Key} AND "Actor" = {candidate.Actor} AND "Wait" = {candidate.Wait}
                AND "Registration" = {candidate.Registration}
            """, token);

    internal override Task<Publication> ReadPublicationAsync(KernelDb db, Candidate candidate, Position position, CancellationToken token) =>
        db.Database.SqlQuery<Publication>($"""
            WITH page AS MATERIALIZED (
                SELECT "Ordinal", "KeepUntil", "CleanupAt"
                FROM "elsa_engine_event_publication"
                WHERE "Tenant" = {candidate.Tenant} AND "Key" = {candidate.Key}
                    AND "Ordinal" > {position.After} AND "Ordinal" <= {position.Through}
                ORDER BY "Ordinal" LIMIT {InMemoryStore.ParkPageLimit}
            ), matching AS (
                SELECT "Ordinal" FROM page
                WHERE "KeepUntil" >= {position.RetainFrom} AND "CleanupAt" = "KeepUntil"
                ORDER BY "Ordinal" LIMIT 1
            )
            SELECT bounds."PageEnd",
                p."Ordinal", p."Occurrence", p."KeepUntil", p."EventId", p."Payload", p."PayloadEscaped"
            FROM (SELECT max("Ordinal") AS "PageEnd" FROM page) bounds LEFT JOIN matching ON true
            LEFT JOIN "elsa_engine_event_publication" p ON p."Ordinal" = matching."Ordinal"
            """).SingleAsync(token);

    internal override Task<int> AdvanceCursorAsync(KernelDb db, Candidate candidate, long after, long through, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_subscription" SET "CatchAfter" = {through}, "CatchThrough" = CASE WHEN "CatchThrough" > {through} THEN "CatchThrough" END
            WHERE "Key" = {candidate.Key} AND "Actor" = {candidate.Actor} AND "Wait" = {candidate.Wait}
                AND "Registration" = {candidate.Registration} AND "CatchAfter" = {after}
            """, token);

    internal override Task<int> RememberAsync(KernelDb db, string occurrence, string delivery, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_live_receipt" ("Occurrence", "Delivery")
            VALUES ({occurrence}, {delivery}) ON CONFLICT DO NOTHING
            """, token);
}

/// <summary>
/// The PostgreSQL live wait statements: the shared text, jsonb_to_recordset and unnest for the proposed waits and delivery
/// ids, and a cursor's root held with FOR SHARE.
/// </summary>
internal sealed class PostgresLiveWaitStatements : CommonLiveWaitStatements
{
    internal static readonly PostgresLiveWaitStatements Instance = new();

    private PostgresLiveWaitStatements() { }

    private protected override string UnpackWaits(string parameter) => $"""
        SELECT "Key", "Actor", "Wait", "index" AS "Index", "registration" AS "Registration"
        FROM jsonb_to_recordset({parameter}::jsonb) AS p("Key" text, "Actor" text, "Wait" text, "index" integer, "registration" text)
        """;

    private protected override string ShareWait => "FOR SHARE OF i, s";

    internal override Task<int> RememberPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_live_receipt" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM unnest({deliveryIds}::text[]) AS deliveries(value)
            """, token);

    internal override Task<List<string>> ClaimPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token) =>
        db.Database.SqlQuery<string>($"""
            INSERT INTO "elsa_engine_event_live_receipt" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM unnest({deliveryIds}::text[]) AS deliveries(value)
            ON CONFLICT DO NOTHING RETURNING "Delivery" AS "Value"
            """).ToListAsync(token);
}

/// <summary>
/// The SQLite live wait statements: the shared text, json_each for the proposed waits and delivery ids, and a cursor's root
/// held by the write transaction.
/// </summary>
internal sealed class SqliteLiveWaitStatements : CommonLiveWaitStatements
{
    internal static readonly SqliteLiveWaitStatements Instance = new();

    private SqliteLiveWaitStatements() { }

    private protected override string UnpackWaits(string parameter) => $"""
        SELECT value->>'$.Key' AS "Key", value->>'$.Actor' AS "Actor", value->>'$.Wait' AS "Wait",
            value->>'$.index' AS "Index", value->>'$.registration' AS "Registration" FROM json_each({parameter})
        """;

    private protected override string ShareWait => "";

    internal override Task<int> RememberPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_live_receipt" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM json_each({Json.Write(deliveryIds)}) deliveries
            """, token);

    // The WHERE keeps SQLite from reading ON CONFLICT as a join's ON.
    internal override Task<List<string>> ClaimPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds, CancellationToken token) =>
        db.Database.SqlQuery<string>($"""
            INSERT INTO "elsa_engine_event_live_receipt" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM json_each({Json.Write(deliveryIds)}) deliveries WHERE true
            ON CONFLICT DO NOTHING RETURNING "Delivery" AS "Value"
            """).ToListAsync(token);
}
