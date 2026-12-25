using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootPublicEventPublications;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event publication statements PostgreSQL and SQLite share: both run the same text. Each engine supplies how it reads the tenant's retention horizon.
/// </summary>
internal abstract class CommonPublicationStatements : PublicationStatements
{
    private const int ReceiptPage = 1_000;

    internal override Task<StoredPublication?> ReadReplayAsync(KernelDb db, string tenant, string key, string operation, long now,
        CancellationToken token) =>
        db.Database.SqlQuery<StoredPublication>($"""
            SELECT found."Incarnation", found."EventId", found."Status" FROM (
                SELECT p."Incarnation", p."EventId", p."ReceiptUntil", coalesce(d."Status", {(int)Contract.PublicationStatus.Matched}) AS "Status"
                FROM "elsa_engine_event_publication" p
                LEFT JOIN "elsa_engine_event_dispatch" d ON d."Occurrence" = p."Occurrence"
                WHERE p."Tenant" = {tenant} AND p."Key" = {key} AND p."Operation" = {operation} AND p."ReceiptUntil" IS NOT NULL
                ORDER BY p."Ordinal" DESC LIMIT 1
            ) found WHERE found."ReceiptUntil" >= {now} OR found."Status" = {(int)Contract.PublicationStatus.Pending}
            """).SingleOrDefaultAsync(token);

    internal override Task<List<int>> ReadPartitionsAsync(KernelDb db,
        CancellationToken token) =>
        db.Database.SqlQuery<int>($"""
            SELECT "PartitionCount" AS "Value" FROM "elsa_engine_reference_issuer"
            """).ToListAsync(token);

    internal override Task<int> ClearReceiptsAsync(KernelDb db, string tenant, string key, string operation, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_event_publication" SET "ReceiptUntil" = NULL
            WHERE "Tenant" = {tenant} AND "Key" = {key} AND "Operation" = {operation} AND "ReceiptUntil" IS NOT NULL
            """, token);

    internal override Task<int> InsertAsync(KernelDb db, string tenant, string key, string id, string operation, Guid incarnation,
        string occurrence, string? payload, bool escaped, long now, long? receiveThrough, long? keepThrough, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_publication"
                ("Tenant","Key","Operation","Incarnation","Occurrence","EventId","Payload","PayloadEscaped","ReceiptUntil","KeepUntil","CleanupAt")
            VALUES ({tenant}, {key}, {operation}, {incarnation.ToString("N")}, {occurrence}, {DurableKeyJson.Write(id)},
                CAST({payload} AS TEXT), {escaped}, CAST({receiveThrough} AS BIGINT), CAST({keepThrough} AS BIGINT), {keepThrough ?? now})
            """, token);

    internal override Task<int> EnsureHorizonAsync(KernelDb db, string tenant,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_horizon" ("Tenant", "Through")
            VALUES ({tenant}, 0) ON CONFLICT ("Tenant") DO NOTHING
            """, token);

    internal override Task<int> AdvanceHorizonAsync(KernelDb db, string tenant, long sweptThrough, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_horizon" ("Tenant", "Through")
            VALUES ({tenant}, {sweptThrough})
            ON CONFLICT ("Tenant") DO UPDATE SET "Through" = CASE
                WHEN "elsa_engine_event_horizon"."Through" < excluded."Through" THEN excluded."Through"
                ELSE "elsa_engine_event_horizon"."Through" END
            """, token);

    internal override Task<List<CleanupKey>> FindCleanupAsync(KernelDb db, long now, CancellationToken token) =>
        db.Database.SqlQueryRaw<CleanupKey>($$"""
            SELECT p."Tenant", p."Key", p."Ordinal" FROM "elsa_engine_event_publication" p
            WHERE p."CleanupAt" < {0} AND {{Uncovered("{0}")}}
            ORDER BY p."CleanupAt", p."Ordinal" LIMIT {{CleanupPage}}
            """, now).ToListAsync(token);

    internal override Task<List<CleanupPublication>> ReadCleanupAsync(KernelDb db, IReadOnlyCollection<CleanupKey> targets, long now,
        CancellationToken token)
    {
        var rows = JournalStatements.For(db).JsonRows("r", [("vTenant", "text"), ("vKey", "text"), ("vOrdinal", "bigint")]);
        return db.Database.SqlQueryRaw<CleanupPublication>($$"""
            SELECT p."Tenant", p."Key", p."Ordinal", p."Occurrence", CASE WHEN p."CleanupAt" = p."KeepUntil" THEN p."KeepUntil" END AS "ClosedKeepUntil"
            FROM "elsa_engine_event_publication" p
            WHERE (p."Tenant", p."Key", p."Ordinal") IN (SELECT "vTenant", "vKey", "vOrdinal" FROM {{rows}})
                AND p."CleanupAt" < {1} AND {{Uncovered("{1}")}}
            """, JsonSerializer.Serialize(targets.Select(target => new object[] { target.Tenant, target.Key, target.Ordinal })), now).ToListAsync(token);
    }

    // Once the horizon advances, no new wait can claim the expired occurrence. An existing entitlement
    // prevented the cleanup from starting. Repeated passes can now drop receipts without reopening coverage.
    internal override Task PruneLiveReceiptsAsync(KernelDb db, string page, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync($$"""
            WITH expired AS MATERIALIZED (
                SELECT "Occurrence", "Delivery" FROM "elsa_engine_event_live_receipt"
                WHERE "Occurrence" IN (SELECT "vOccurrence" FROM {{PageRows(db)}})
                ORDER BY "Occurrence", "Delivery" LIMIT {{ReceiptPage}}
            )
            DELETE FROM "elsa_engine_event_live_receipt" WHERE ("Occurrence", "Delivery") IN (SELECT "Occurrence", "Delivery" FROM expired)
            """, [page], token);

    internal override Task PruneBoundTargetsAsync(KernelDb db, string page, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync($$"""
            WITH candidates AS MATERIALIZED (
                SELECT "Tenant", "Publication", "Registration", CAST(octet_length("Start") AS BIGINT) + coalesce(octet_length("Payload"), 0)
                    + octet_length("Registration") + octet_length("Key") + octet_length("Wait")
                    + octet_length("EventId") + octet_length("Reference") AS "Bytes"
                FROM "elsa_engine_event_target"
                WHERE ("Tenant", "Publication") IN (SELECT "vTenant", "vOccurrence" FROM {{PageRows(db)}}) AND "Reference" IS NOT NULL
                ORDER BY "Tenant", "Publication", "Registration" LIMIT {{InMemoryStore.ParkPageLimit}}
            ), budget AS (
                SELECT "Tenant", "Publication", "Registration", row_number() OVER page AS "Position", sum("Bytes") OVER page AS "Bytes"
                FROM candidates WINDOW page AS (ORDER BY "Tenant", "Publication", "Registration" ROWS UNBOUNDED PRECEDING)
            )
            DELETE FROM "elsa_engine_event_target" WHERE "Reference" IS NOT NULL AND ("Tenant", "Publication", "Registration") IN (
                SELECT "Tenant", "Publication", "Registration" FROM budget WHERE "Position" = 1 OR "Bytes" <= {{ParkRecoveryCredit.LimitBytes}})
            """, [page], token);

    internal override Task CloseAsync(KernelDb db, string page, long now, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync($$"""
            UPDATE "elsa_engine_event_publication" SET "Payload" = NULL, "PayloadEscaped" = false, "KeepUntil" = NULL, "CleanupAt" = "ReceiptUntil"
            WHERE {{Delivered(db)}} AND "ReceiptUntil" >= {1}
            """, [page, now], token);

    // The dispatch goes first: its delete still finds the publication that says whether the receipt is kept.
    internal override Task DeleteAsync(KernelDb db, string page, long now, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync($$"""
            DELETE FROM "elsa_engine_event_dispatch" WHERE "Occurrence" IN (
                SELECT "Occurrence" FROM "elsa_engine_event_publication" WHERE {{Delivered(db)}} AND coalesce("ReceiptUntil", 0) < {1});
            DELETE FROM "elsa_engine_event_publication" WHERE {{Delivered(db)}} AND coalesce("ReceiptUntil", 0) < {1};
            """, [page, now], token);

    /// <summary>No wait, start or dispatch still needs publication <c>p</c>. <paramref name="now"/> names the clock parameter.</summary>
    private static string Uncovered(string now) => $"""
        NOT EXISTS (SELECT 1 FROM "elsa_engine_event_start_wait" r
            WHERE r."Tenant" = p."Tenant" AND r."Key" = p."Key" AND p."KeepUntil" >= r."RetainFrom"
                AND p."CleanupAt" = p."KeepUntil" AND p."Ordinal" > r."CatchAfter" AND p."Ordinal" <= r."CatchThrough")
        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" r
            WHERE r."Tenant" = p."Tenant" AND r."Key" = p."Key" AND p."KeepUntil" >= r."RetainFrom"
                AND p."CleanupAt" = p."KeepUntil" AND p."Ordinal" > r."CatchAfter" AND p."Ordinal" <= r."CatchThrough")
        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_target" t
            WHERE t."Tenant" = p."Tenant" AND t."Publication" = p."Occurrence" AND t."Reference" IS NULL)
        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_dispatch" d
            WHERE d."Occurrence" = p."Occurrence" AND (d."Status" = 0 OR (d."Status" = 2 AND p."ReceiptUntil" >= {now})))
        """;

    private static string PageRows(KernelDb db) =>
        JournalStatements.For(db).JsonRows("r", [("vTenant", "text"), ("vKey", "text"), ("vOrdinal", "bigint"), ("vOccurrence", "text")]);

    /// <summary>The publications of the page that have no live delivery receipt and no captured start intent left.</summary>
    private static string Delivered(KernelDb db) => $"""
        ("Tenant", "Key", "Ordinal") IN (SELECT "vTenant", "vKey", "vOrdinal" FROM {PageRows(db)})
            AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_live_receipt" l WHERE l."Occurrence" = "elsa_engine_event_publication"."Occurrence")
            AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_target" t
                WHERE t."Tenant" = "elsa_engine_event_publication"."Tenant" AND t."Publication" = "elsa_engine_event_publication"."Occurrence")
        """;
}

/// <summary>
/// The PostgreSQL publication statements: the shared text, and the retention horizon held with
/// FOR SHARE.
/// </summary>
internal sealed class PostgresPublicationStatements : CommonPublicationStatements
{
    internal static readonly PostgresPublicationStatements Instance = new();

    private PostgresPublicationStatements() { }

    internal override Task<List<long>> ReadHorizonAsync(KernelDb db, string tenant,
        CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT h."Through" AS "Value" FROM "elsa_engine_event_horizon" h
            WHERE h."Tenant" = {tenant} FOR SHARE OF h
            """).ToListAsync(token);
}

/// <summary>
/// The SQLite publication statements: the shared text, and the retention horizon read under the write transaction.
/// </summary>
internal sealed class SqlitePublicationStatements : CommonPublicationStatements
{
    internal static readonly SqlitePublicationStatements Instance = new();

    private SqlitePublicationStatements() { }

    internal override Task<List<long>> ReadHorizonAsync(KernelDb db, string tenant,
        CancellationToken token) =>
        db.Database.SqlQuery<long>($"""SELECT "Through" AS "Value" FROM "elsa_engine_event_horizon" WHERE "Tenant" = {tenant}""").ToListAsync(token);
}
