using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootPublicEventPublications;
using static Kernel.EntityFramework.RootPublicEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The public Event publication statements PostgreSQL and SQLite share: both run the same text, bound to their own source
/// by the caller. Each engine supplies how it reads the tenant's retention horizon.
/// </summary>
internal abstract class CommonPublicationStatements : PublicationStatements
{
    private const string Uncovered = """
        AND NOT EXISTS (SELECT 1 FROM "FoundationPublicEventStarts" r
            WHERE r."Tenant" = p."Tenant" AND r."Key" = p."Key" AND p."KeepUntil" >= r."RetainFrom"
                AND p."CleanupAt" = p."KeepUntil" AND p."Ordinal" > r."CatchAfter" AND p."Ordinal" <= r."CatchThrough")
        AND NOT EXISTS (SELECT 1 FROM "FoundationPublicEventLiveWaits" r
            WHERE r."Tenant" = p."Tenant" AND r."Key" = p."Key" AND p."KeepUntil" >= r."RetainFrom"
                AND p."CleanupAt" = p."KeepUntil" AND p."Ordinal" > r."CatchAfter" AND p."Ordinal" <= r."CatchThrough")
        AND NOT EXISTS (SELECT 1 FROM "FoundationPublicEventTargets" t
            WHERE t."Tenant" = p."Tenant" AND t."Publication" = p."Occurrence" AND t."Reference" IS NULL)
        """;

    internal override Task<List<StoredPublication>> ReadReplayAsync(KernelDb db, string tenant, string key, string operation, long now,
        bool paged, Func<FormattableString, FormattableString> bindSource, CancellationToken token)
    {
        var status = paged ? """coalesce(d."Status", 1)""" : "1";
        var dispatch = paged
            ? """LEFT JOIN "FoundationPublicEventDispatch" d ON d."Occurrence" = p."Occurrence" """
            : "";
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT source."SourceReady", found."Incarnation", found."EventId", found."Status" FROM source LEFT JOIN (
                SELECT p."Incarnation", p."EventId", p."ReceiptUntil", /*status*/ AS "Status"
                FROM "FoundationPublicEventPublications" p /*dispatch*/
                WHERE p."Tenant" = {tenant} AND p."Key" = {key} AND p."Operation" = {operation} AND p."ReceiptUntil" IS NOT NULL
                ORDER BY p."Ordinal" DESC LIMIT 1
            ) found ON source."SourceReady" AND (found."ReceiptUntil" >= {now} OR found."Status" = {(int)Contract.PublicationStatus.Pending})
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*status*/", status, StringComparison.Ordinal)
            .Replace("/*dispatch*/", dispatch, StringComparison.Ordinal), query.GetArguments());
        return db.Database.SqlQuery<StoredPublication>(bindSource(query)).ToListAsync(token);
    }

    internal override Task<List<int>> ReadPartitionsAsync(KernelDb db, Func<FormattableString, FormattableString> bindSource,
        CancellationToken token) =>
        db.Database.SqlQuery<int>(bindSource($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT "Partitions" AS "Value" FROM "FoundationRootIssuer", source WHERE "SourceReady"
            """)).ToListAsync(token);

    internal override Task<int> ClearReceiptsAsync(KernelDb db, string tenant, string key, string operation,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(bindSource($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "FoundationPublicEventPublications" SET "ReceiptUntil" = NULL
            WHERE "Tenant" = {tenant} AND "Key" = {key} AND "Operation" = {operation} AND "ReceiptUntil" IS NOT NULL
                AND (SELECT "SourceReady" FROM source)
            """), token);

    internal override Task<int> InsertAsync(KernelDb db, string tenant, string key, string id, string operation, Guid incarnation,
        string occurrence, string? payload, bool escaped, long now, long? receiveThrough, long? keepThrough,
        Func<FormattableString, FormattableString> bindSource, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(bindSource($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventPublications"
                ("Tenant","Key","Operation","Incarnation","Occurrence","EventId","Payload","PayloadEscaped","ReceiptUntil","KeepUntil","CleanupAt")
            SELECT {tenant}, {key}, {operation}, {incarnation.ToString("N")}, {occurrence}, {DurableKeyJson.Write(id)},
                CAST({payload} AS TEXT), {escaped}, CAST({receiveThrough} AS BIGINT), CAST({keepThrough} AS BIGINT), {keepThrough ?? now}
            FROM source WHERE "SourceReady"
            """), token);

    internal override Task<int> EnsureHorizonAsync(KernelDb db, string tenant, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventHorizons" ("Tenant", "Through")
            SELECT {tenant}, 0 FROM source WHERE "SourceReady" ON CONFLICT ("Tenant") DO NOTHING
            """, bind), token);

    internal override Task<int> AdvanceHorizonAsync(KernelDb db, string tenant, long sweptThrough,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            INSERT INTO "FoundationPublicEventHorizons" ("Tenant", "Through")
            SELECT {tenant}, {sweptThrough} FROM source WHERE "SourceReady"
            ON CONFLICT ("Tenant") DO UPDATE SET "Through" = CASE
                WHEN "FoundationPublicEventHorizons"."Through" < excluded."Through" THEN excluded."Through"
                ELSE "FoundationPublicEventHorizons"."Through" END
            """, bind), token);

    internal override Task<CleanupKey> FindCleanupAsync(KernelDb db, long now, bool paged,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<CleanupKey>(CleanupSql($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), expired AS (
                SELECT p."Tenant", p."Key", p."Ordinal" FROM "FoundationPublicEventPublications" p
                WHERE p."CleanupAt" < {now} AND (SELECT "SourceReady" FROM source) /*uncovered*/
                ORDER BY p."CleanupAt", p."Ordinal" LIMIT 1
            )
            SELECT source."SourceReady", expired.* FROM source LEFT JOIN expired ON true
            """, paged, now, bind)).SingleAsync(token);

    internal override Task<CleanupPublication> ReadCleanupAsync(KernelDb db, CleanupKey target, long now, bool paged,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<CleanupPublication>(CleanupSql($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), expired AS (
                SELECT p."Occurrence", p."ReceiptUntil", CASE WHEN p."CleanupAt" = p."KeepUntil" THEN p."KeepUntil" END AS "ClosedKeepUntil"
                FROM "FoundationPublicEventPublications" p
                WHERE p."Tenant" = {target.Tenant} AND p."Key" = {target.Key} AND p."Ordinal" = {target.Ordinal}
                    AND p."CleanupAt" < {now} AND (SELECT "SourceReady" FROM source) /*uncovered*/
            )
            SELECT source."SourceReady", expired.* FROM source LEFT JOIN expired ON true
            """, paged, now, bind)).SingleAsync(token);

    internal override Task<int> DeleteLiveReceiptsAsync(KernelDb db, string occurrence, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            DELETE FROM "FoundationPublicEventLiveReceipts" WHERE "Occurrence" = {occurrence}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    // Once the horizon advances, no new wait can claim the expired occurrence. An existing entitlement
    // prevented the cleanup from starting. Repeated passes can now drop receipts without reopening coverage.
    internal override Task<int> PruneLiveReceiptsAsync(KernelDb db, string occurrence, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), expired AS MATERIALIZED (
                SELECT "Delivery" FROM "FoundationPublicEventLiveReceipts"
                WHERE "Occurrence" = {occurrence} AND (SELECT "SourceReady" FROM source)
                ORDER BY "Delivery" LIMIT {InMemoryStore.ParkPageLimit}
            )
            DELETE FROM "FoundationPublicEventLiveReceipts"
            WHERE "Occurrence" = {occurrence} AND "Delivery" IN (SELECT "Delivery" FROM expired)
            """, bind), token);

    internal override Task<int> DeleteBoundTargetsAsync(KernelDb db, string tenant, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            DELETE FROM "FoundationPublicEventTargets" WHERE "Tenant" = {tenant} AND "Publication" = {occurrence}
                AND "Reference" IS NOT NULL AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<int> PruneBoundTargetsAsync(KernelDb db, string tenant, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/), candidates AS MATERIALIZED (
                SELECT "Registration", CAST(octet_length("Start") AS BIGINT) + coalesce(octet_length("Payload"), 0)
                    + octet_length("Registration") + octet_length("Key") + octet_length("Wait")
                    + octet_length("EventId") + octet_length("Reference") AS "Bytes"
                FROM "FoundationPublicEventTargets"
                WHERE "Tenant" = {tenant} AND "Publication" = {occurrence} AND "Reference" IS NOT NULL
                    AND (SELECT "SourceReady" FROM source)
                ORDER BY "Registration" LIMIT {InMemoryStore.ParkPageLimit}
            ), budget AS (
                SELECT "Registration", row_number() OVER page AS "Position", sum("Bytes") OVER page AS "Bytes"
                FROM candidates WINDOW page AS (ORDER BY "Registration" ROWS UNBOUNDED PRECEDING)
            )
            DELETE FROM "FoundationPublicEventTargets"
            WHERE "Tenant" = {tenant} AND "Publication" = {occurrence} AND "Reference" IS NOT NULL AND "Registration" IN (
                SELECT "Registration" FROM budget WHERE "Position" = 1 OR "Bytes" <= {ParkRecoveryCredit.LimitBytes})
            """, bind), token);

    internal override Task<int> CloseAsync(KernelDb db, CleanupKey target, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            UPDATE "FoundationPublicEventPublications" SET "Payload" = NULL, "PayloadEscaped" = false, "KeepUntil" = NULL, "CleanupAt" = "ReceiptUntil"
            WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key} AND "Ordinal" = {target.Ordinal}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<int> DeleteAsync(KernelDb db, CleanupKey target, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            DELETE FROM "FoundationPublicEventPublications"
            WHERE "Tenant" = {target.Tenant} AND "Key" = {target.Key} AND "Ordinal" = {target.Ordinal}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    private static FormattableString CleanupSql(FormattableString query, bool paged, long now,
        Func<FormattableString, FormattableString>? bind)
    {
        var clock = "{" + query.ArgumentCount + "}";
        var uncovered = paged ? Uncovered + $"""
            AND NOT EXISTS (SELECT 1 FROM "FoundationPublicEventDispatch" d
                WHERE d."Occurrence" = p."Occurrence" AND (d."Status" = 0 OR (d."Status" = 2 AND p."ReceiptUntil" >= {clock})))
            """ : Uncovered;
        return Bind(FormattableStringFactory.Create(query.Format.Replace("/*uncovered*/", uncovered, StringComparison.Ordinal),
            paged ? [.. query.GetArguments(), now] : query.GetArguments()), bind);
    }
}

/// <summary>
/// The PostgreSQL publication statements: the shared text, and the retention horizon read inside the source and held with
/// FOR SHARE.
/// </summary>
internal sealed class PostgresPublicationStatements : CommonPublicationStatements
{
    internal static readonly PostgresPublicationStatements Instance = new();

    private PostgresPublicationStatements() { }

    internal override Task<List<long>> ReadHorizonAsync(KernelDb db, string tenant, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.SqlQuery<long>(Bind($"""
            WITH source AS MATERIALIZED (/*public-event-start-source*/)
            SELECT h."Through" AS "Value" FROM "FoundationPublicEventHorizons" h, source
            WHERE h."Tenant" = {tenant} AND "SourceReady" FOR SHARE OF h
            """, bind)).ToListAsync(token);
}

/// <summary>
/// The SQLite publication statements: the shared text, and the retention horizon read under the write transaction.
/// </summary>
internal sealed class SqlitePublicationStatements : CommonPublicationStatements
{
    internal static readonly SqlitePublicationStatements Instance = new();

    private SqlitePublicationStatements() { }

    internal override Task<List<long>> ReadHorizonAsync(KernelDb db, string tenant, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.SqlQuery<long>(Bind((FormattableString)$"""SELECT "Through" AS "Value" FROM "FoundationPublicEventHorizons" WHERE "Tenant" = {tenant}""",
            bind)).ToListAsync(token);
}
