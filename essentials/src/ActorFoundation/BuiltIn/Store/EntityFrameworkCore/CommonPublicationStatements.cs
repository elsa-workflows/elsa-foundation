using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootPublicEventPublications;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event publication statements PostgreSQL and SQLite share: both run the same text. Each engine supplies how it reads the tenant's retention horizon.
/// </summary>
internal abstract class CommonPublicationStatements : PublicationStatements
{
    private const string Uncovered = """
        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_start_wait" r
            WHERE r."Tenant" = p."Tenant" AND r."Key" = p."Key" AND p."KeepUntil" >= r."RetainFrom"
                AND p."CleanupAt" = p."KeepUntil" AND p."Ordinal" > r."CatchAfter" AND p."Ordinal" <= r."CatchThrough")
        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_subscription" r
            WHERE r."Tenant" = p."Tenant" AND r."Key" = p."Key" AND p."KeepUntil" >= r."RetainFrom"
                AND p."CleanupAt" = p."KeepUntil" AND p."Ordinal" > r."CatchAfter" AND p."Ordinal" <= r."CatchThrough")
        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_target" t
            WHERE t."Tenant" = p."Tenant" AND t."Publication" = p."Occurrence" AND t."Reference" IS NULL)
        AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_dispatch" d
            WHERE d."Occurrence" = p."Occurrence" AND (d."Status" = 0 OR (d."Status" = 2 AND p."ReceiptUntil" >= {CLOCK})))
        """;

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

    internal override Task<CleanupKey?> FindCleanupAsync(KernelDb db, long now, CancellationToken token) =>
        db.Database.SqlQuery<CleanupKey>(CleanupSql($"""
            SELECT p."Tenant", p."Key", p."Ordinal" FROM "elsa_engine_event_publication" p
            WHERE p."CleanupAt" < {now} /*uncovered*/
            ORDER BY p."CleanupAt", p."Ordinal" LIMIT 1
            """, now)).SingleOrDefaultAsync(token);

    internal override Task<CleanupPublication?> ReadCleanupAsync(KernelDb db, CleanupKey target, long now, CancellationToken token) =>
        db.Database.SqlQuery<CleanupPublication>(CleanupSql($"""
            SELECT p."Occurrence", p."ReceiptUntil", CASE WHEN p."CleanupAt" = p."KeepUntil" THEN p."KeepUntil" END AS "ClosedKeepUntil"
            FROM "elsa_engine_event_publication" p
            WHERE p."Tenant" = {target.Tenant} AND p."Key" = {target.Key} AND p."Ordinal" = {target.Ordinal}
                AND p."CleanupAt" < {now} /*uncovered*/
            """, now)).SingleOrDefaultAsync(token);

    // Once the horizon advances, no new wait can claim the expired occurrence. An existing entitlement
    // prevented the cleanup from starting. Repeated passes can now drop receipts without reopening coverage.
    internal override Task<int> PruneLiveReceiptsAsync(KernelDb db, string occurrence,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH expired AS MATERIALIZED (
                SELECT "Delivery" FROM "elsa_engine_event_live_receipt"
                WHERE "Occurrence" = {occurrence}
                ORDER BY "Delivery" LIMIT {InMemoryStore.ParkPageLimit}
            )
            DELETE FROM "elsa_engine_event_live_receipt"
            WHERE "Occurrence" = {occurrence} AND "Delivery" IN (SELECT "Delivery" FROM expired)
            """, token);

    internal override Task<int> PruneBoundTargetsAsync(KernelDb db, string tenant, string occurrence, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            WITH candidates AS MATERIALIZED (
                SELECT "Registration", CAST(octet_length("Start") AS BIGINT) + coalesce(octet_length("Payload"), 0)
                    + octet_length("Registration") + octet_length("Key") + octet_length("Wait")
                    + octet_length("EventId") + octet_length("Reference") AS "Bytes"
                FROM "elsa_engine_event_target"
                WHERE "Tenant" = {tenant} AND "Publication" = {occurrence} AND "Reference" IS NOT NULL
                ORDER BY "Registration" LIMIT {InMemoryStore.ParkPageLimit}
            ), budget AS (
                SELECT "Registration", row_number() OVER page AS "Position", sum("Bytes") OVER page AS "Bytes"
                FROM candidates WINDOW page AS (ORDER BY "Registration" ROWS UNBOUNDED PRECEDING)
            )
            DELETE FROM "elsa_engine_event_target"
            WHERE "Tenant" = {tenant} AND "Publication" = {occurrence} AND "Reference" IS NOT NULL AND "Registration" IN (
                SELECT "Registration" FROM budget WHERE "Position" = 1 OR "Bytes" <= {ParkRecoveryCredit.LimitBytes})
            """, token);

    internal override Task<int> CloseAsync(KernelDb db, CleanupKey target,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_event_publication" SET "Payload" = NULL, "PayloadEscaped" = false, "KeepUntil" = NULL, "CleanupAt" = "ReceiptUntil"
            WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key} AND "Ordinal" = {target.Ordinal}
            """, token);

    internal override Task<int> DeleteAsync(KernelDb db, CleanupKey target, string occurrence,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_event_dispatch" WHERE "Occurrence" = {occurrence};
            DELETE FROM "elsa_engine_event_live_receipt" WHERE "Occurrence" = {occurrence};
            DELETE FROM "elsa_engine_event_publication" WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key} AND "Ordinal" = {target.Ordinal};
            """, token);

    private static FormattableString CleanupSql(FormattableString query, long now) =>
        FormattableStringFactory.Create(query.Format.Replace("/*uncovered*/",
                Uncovered.Replace("{CLOCK}", "{" + query.ArgumentCount + "}", StringComparison.Ordinal), StringComparison.Ordinal),
            [.. query.GetArguments(), now]);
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
