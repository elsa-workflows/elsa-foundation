using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootPublicEventLiveWaits;
using static Kernel.EntityFramework.RootPublicEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event live wait statements PostgreSQL and SQLite share: both run the same text, bound to their own source by
/// the caller. Each engine supplies how it unpacks the proposed waits and the delivery ids, and how it holds a cursor's root.
/// </summary>
internal abstract class CommonLiveWaitStatements : LiveWaitStatements
{
    /// <summary>A query of the proposed waits in the JSON array bound at <paramref name="parameter"/>.</summary>
    private protected abstract string UnpackWaits(string parameter);

    /// <summary>The locking clause that holds a cursor's root instance and subscription until the transaction ends.</summary>
    private protected abstract string ShareWait { get; }

    internal override Task<List<NewWait>> FindAbsentAsync(KernelDb db, string packed, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), proposed AS (/*waits*/),
            absent AS (
                SELECT w."Index" FROM proposed w WHERE (SELECT "SourceReady" FROM source)
                    AND NOT EXISTS (SELECT 1 FROM "Subscriptions" s
                        WHERE s."Key" = w."Key" AND s."Instance" = w."Instance" AND s."Wait" = w."Wait")
            )
            SELECT source."SourceReady", absent."Index" FROM source LEFT JOIN absent ON true
            """;
        return db.Database.SqlQuery<NewWait>(BindProposed(query, packed, bind)).ToListAsync(token);
    }

    internal override Task<int> InsertCursorsAsync(KernelDb db, string tenant, string packed, long retainedFrom,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), proposed AS (/*waits*/)
            INSERT INTO "FoundationPublicEventLiveWaits"
                ("Tenant", "Key", "Instance", "Wait", "Registration", "RetainFrom", "CatchAfter", "CatchThrough")
            SELECT {tenant}, s."Key", s."Instance", s."Wait", w."Registration", {retainedFrom}, 0,
                coalesce((SELECT p."Ordinal" FROM "FoundationPublicEventPublications" p
                    WHERE p."Tenant" = {tenant} AND p."Key" = s."Key"
                    ORDER BY p."Ordinal" DESC LIMIT 1), 0)
            FROM source, proposed w JOIN "Subscriptions" s
                ON s."Key" = w."Key" AND s."Instance" = w."Instance" AND s."Wait" = w."Wait"
            JOIN "Instances" i ON i."Id" = s."Instance" AND i."Partition" = s."Partition"
            WHERE "SourceReady" AND s."Start" IS NULL AND i."FoundationTenant" = {tenant} AND i."FoundationReference" IS NOT NULL
                AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."FoundationParkAt" IS NULL
            """;
        return db.Database.ExecuteSqlInterpolatedAsync(BindProposed(query, packed, bind), token);
    }

    private FormattableString BindProposed(FormattableString query, string packed, Func<FormattableString, FormattableString>? bind)
    {
        // JSON reduces the proposed waits to one parameter for either engine. The shape has fields for either step.
        var parameter = "{" + query.ArgumentCount + "}";
        return Bind(FormattableStringFactory.Create(query.Format.Replace("/*waits*/", UnpackWaits(parameter), StringComparison.Ordinal),
            [.. query.GetArguments(), packed]), bind);
    }

    internal override Task<Candidate> FindCatchUpAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.SqlQuery<Candidate>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), pending AS (
                SELECT "Tenant", "Key", "Instance" AS "Actor", "Wait", "Registration"
                FROM "FoundationPublicEventLiveWaits" WHERE "CatchAfter" < "CatchThrough"
                    AND (SELECT "SourceReady" FROM source)
                ORDER BY "Tenant", "Key", "Instance", "Wait" LIMIT 1
            )
            SELECT source."SourceReady", pending.* FROM source LEFT JOIN pending ON true
            """, bind)).SingleAsync(token);

    internal override Task<Position> ReadPositionAsync(KernelDb db, Candidate candidate,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var query = (FormattableString)$"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), position AS MATERIALIZED (
                SELECT b."Reference", i."Partition", r."CatchAfter" AS "After", r."CatchThrough" AS "Through", r."RetainFrom"
                FROM "FoundationPublicEventLiveWaits" r JOIN "Subscriptions" s
                    ON s."Key" = r."Key" AND s."Instance" = r."Instance" AND s."Wait" = r."Wait"
                JOIN "Instances" i ON i."Id" = s."Instance" AND i."Partition" = s."Partition"
                JOIN "FoundationRootBirths" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                    AND b."Tenant" = i."FoundationTenant" AND b."Reference" = i."FoundationReference" AND b."Creation" = 1
                WHERE r."Tenant" = {candidate.Tenant} AND r."Key" = {candidate.Key} AND r."Instance" = {candidate.Actor}
                    AND r."Wait" = {candidate.Wait} AND r."Registration" = {candidate.Registration}
                    AND r."CatchAfter" < r."CatchThrough" AND s."Start" IS NULL AND i."FoundationTenant" = r."Tenant"
                    AND i."Status" = {(int)InstanceStatus.Running} AND NOT i."Retired" AND i."FoundationParkAt" IS NULL
                    AND (SELECT "SourceReady" FROM source)
                /*lock-wait*/
            )
            SELECT source."SourceReady", position.* FROM source LEFT JOIN position ON true
            """;
        query = FormattableStringFactory.Create(
            query.Format.Replace("/*lock-wait*/", ShareWait, StringComparison.Ordinal), query.GetArguments());
        return db.Database.SqlQuery<Position>(Bind(query, bind)).SingleAsync(token);
    }

    internal override Task<int> DeleteCursorAsync(KernelDb db, Candidate candidate, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            DELETE FROM "FoundationPublicEventLiveWaits"
            WHERE "Key" = {candidate.Key} AND "Instance" = {candidate.Actor} AND "Wait" = {candidate.Wait}
                AND "Registration" = {candidate.Registration} AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<Publication> ReadPublicationAsync(KernelDb db, Candidate candidate, Position position,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<Publication>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), page AS MATERIALIZED (
                SELECT "Ordinal", "KeepUntil", "CleanupAt"
                FROM "FoundationPublicEventPublications"
                WHERE "Tenant" = {candidate.Tenant} AND "Key" = {candidate.Key}
                    AND "Ordinal" > {position.After} AND "Ordinal" <= {position.Through}
                    AND (SELECT "SourceReady" FROM source)
                ORDER BY "Ordinal" LIMIT {InMemoryStore.ParkPageLimit}
            ), matching AS (
                SELECT "Ordinal" FROM page
                WHERE "KeepUntil" >= {position.RetainFrom} AND "CleanupAt" = "KeepUntil"
                ORDER BY "Ordinal" LIMIT 1
            )
            SELECT source."SourceReady", (SELECT max("Ordinal") FROM page) AS "PageEnd",
                p."Ordinal", p."Occurrence", p."KeepUntil", p."EventId", p."Payload", p."PayloadEscaped"
            FROM source LEFT JOIN matching ON true
            LEFT JOIN "FoundationPublicEventPublications" p ON p."Ordinal" = matching."Ordinal"
            """, bind)).SingleAsync(token);

    internal override Task<int> AdvanceCursorAsync(KernelDb db, Candidate candidate, long? after, long? through,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "FoundationPublicEventLiveWaits" SET "CatchAfter" = {through}
            WHERE "Key" = {candidate.Key} AND "Instance" = {candidate.Actor} AND "Wait" = {candidate.Wait}
                AND "Registration" = {candidate.Registration} AND "CatchAfter" = {after}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<int> RememberAsync(KernelDb db, string occurrence, string delivery,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventLiveReceipts" ("Occurrence", "Delivery")
            SELECT {occurrence}, {delivery} FROM source WHERE "SourceReady" ON CONFLICT DO NOTHING
            """, bind), token);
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
        SELECT "Key", "Instance", "Wait", "index" AS "Index", "registration" AS "Registration"
        FROM jsonb_to_recordset({parameter}::jsonb) AS p("Key" text, "Instance" text, "Wait" text, "index" integer, "registration" text)
        """;

    private protected override string ShareWait => "FOR SHARE OF i, s";

    internal override Task<int> RememberPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventLiveReceipts" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM unnest({deliveryIds}::text[]) AS deliveries(value) CROSS JOIN source WHERE "SourceReady"
            """, bind), token);

    internal override Task<List<string>> ClaimPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<string>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventLiveReceipts" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM unnest({deliveryIds}::text[]) AS deliveries(value) CROSS JOIN source WHERE "SourceReady"
            ON CONFLICT DO NOTHING RETURNING "Delivery" AS "Value"
            """, bind)).ToListAsync(token);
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
        SELECT value->>'$.Key' AS "Key", value->>'$.Instance' AS "Instance", value->>'$.Wait' AS "Wait",
            value->>'$.index' AS "Index", value->>'$.registration' AS "Registration" FROM json_each({parameter})
        """;

    private protected override string ShareWait => "";

    internal override Task<int> RememberPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventLiveReceipts" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM json_each({Json.Write(deliveryIds)}) deliveries CROSS JOIN source WHERE "SourceReady"
            """, bind), token);

    internal override Task<List<string>> ClaimPublishedAsync(KernelDb db, string occurrence, string[] deliveryIds,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<string>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventLiveReceipts" ("Occurrence", "Delivery")
            SELECT {occurrence}, deliveries.value FROM json_each({Json.Write(deliveryIds)}) deliveries CROSS JOIN source WHERE "SourceReady"
            ON CONFLICT DO NOTHING RETURNING "Delivery" AS "Value"
            """, bind)).ToListAsync(token);
}
