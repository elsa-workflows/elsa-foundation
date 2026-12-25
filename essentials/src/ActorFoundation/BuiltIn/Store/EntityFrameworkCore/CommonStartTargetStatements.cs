using System.Runtime.CompilerServices;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The authored Event start statements PostgreSQL and SQLite share: both run the same text. Each engine supplies its byte sizes, clock, the larger-of function, the target lock, the slot and key locks, and how
/// it unpacks JSON rows.
/// </summary>
internal abstract class CommonStartTargetStatements : StartTargetStatements
{
    /// <summary>The byte size of a registration's authority, as <c>r."Authority"</c>.</summary>
    private protected abstract string AuthorityBytes { get; }

    /// <summary>The byte size of a target's authority and payload.</summary>
    private protected abstract string TargetBytes { get; }

    /// <summary>The database clock in Unix milliseconds.</summary>
    private protected abstract string Clock { get; }

    /// <summary>The function that returns the larger of two values.</summary>
    private protected abstract string Greatest { get; }

    /// <summary>The <c>selected</c> table of the identities in parameter 0.</summary>
    private protected abstract string SelectedTable { get; }

    /// <summary>The packed payload in parameter 4.</summary>
    private protected abstract string PayloadParameter { get; }

    /// <summary>The locking clause that holds the checked target until the transaction ends, or empty.</summary>
    private protected abstract string LockTarget(bool lockRow);

    internal override bool LocksTarget(bool lockRow) => LockTarget(lockRow).Length > 0;

    internal override Task<SlotState?> ReadSlotAsync(KernelDb db, string tenant, string slot, CancellationToken token) =>
        db.Database.SqlQuery<SlotState>($"""
            SELECT s."Revision", s."Fingerprint" FROM "elsa_engine_event_start_slot" s WHERE s."Tenant" = {tenant} AND s."Slot" = {slot}
            """).SingleOrDefaultAsync(token);

    internal override Task<int> UpsertSlotAsync(KernelDb db, string tenant, string slot, long revision, string fingerprint, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_event_start_slot" ("Tenant", "Slot", "Revision", "Fingerprint")
                VALUES ({tenant}, {slot}, {revision}, {fingerprint})
                ON CONFLICT ("Tenant", "Slot") DO UPDATE SET "Revision" = excluded."Revision", "Fingerprint" = excluded."Fingerprint"
                WHERE "elsa_engine_event_start_slot"."Revision" < excluded."Revision"
                """, token);

    internal override Task<int> DeleteRegistrationsAsync(KernelDb db, string tenant, string slot, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_event_start_registration" WHERE "Tenant" = {tenant} AND "Slot" = {slot}
            """, token);

    internal override Task<List<MatchRow>> FindMatchesAsync(KernelDb db, string tenant, string key, int limit, CancellationToken token)
    {
        FormattableString quote = $"""
            SELECT r."Slot", r."Node", slots."Revision", /*authority-bytes*/ AS "Bytes"
            FROM "elsa_engine_event_start_registration" r
            JOIN "elsa_engine_event_start_slot" slots ON slots."Tenant" = r."Tenant" AND slots."Slot" = r."Slot"
            WHERE r."Tenant" = {tenant} AND r."Key" = {key}
            ORDER BY r."Slot", r."Node" LIMIT {limit}
            """;
        quote = FormattableStringFactory.Create(quote.Format.Replace("/*authority-bytes*/", AuthorityBytes, StringComparison.Ordinal),
            quote.GetArguments());
        return db.Database.SqlQuery<MatchRow>(quote).ToListAsync(token);
    }

    internal override Task<int> InsertMatchesAsync(KernelDb db, string identities, string tenant, string key, string eventId,
        string? packedPayload, long publicationUntil, string stagedOccurrence, CancellationToken token)
    {
        var insert = FormattableStringFactory.Create($$"""
            INSERT INTO "elsa_engine_event_start_target" ("Tenant", "Id", "Slot", "Node", "Revision", "Key", "EventId", "Authority", "Payload", "ReceiptUntil")
            SELECT r."Tenant", selected."Id", r."Slot", r."Node", selected."Revision", r."Key", {3}, r."Authority", {{PayloadParameter}}, {5}
            FROM {{SelectedTable}}
            JOIN "elsa_engine_event_start_page" r ON r."Occurrence" = {6} AND r."Tenant" = {1}
                AND r."Slot" = selected."Slot" AND r."Node" = selected."Node" AND r."Key" = {2} AND r."Revision" = selected."Revision"
            """, identities, tenant, key, eventId, packedPayload, publicationUntil, stagedOccurrence);
        return db.Database.ExecuteSqlInterpolatedAsync(insert, token);
    }

    internal override Task<TargetRow[]> ListTargetsAsync(KernelDb db, string tenant, string? after, CancellationToken token)
    {
        FormattableString query = $"""
            WITH sized AS MATERIALIZED (
                SELECT "Id", /*target-bytes*/ AS "Bytes" FROM "elsa_engine_event_start_target"
                WHERE "Tenant" = {tenant} AND "Id" > {after ?? ""} AND "Reference" IS NULL
                ORDER BY "Id" LIMIT {PageSize}
            ), quoted AS MATERIALIZED (
                SELECT "Id", sum("Bytes") OVER (ORDER BY "Id") AS "Through",
                    row_number() OVER (ORDER BY "Id") AS "Ordinal" FROM sized
            ), page AS MATERIALIZED (
                SELECT t."Id", t."Slot", t."Revision", t."EventId", t."Key", t."Payload", t."Authority"
                FROM quoted q JOIN "elsa_engine_event_start_target" t ON t."Tenant" = {tenant} AND t."Id" = q."Id"
                WHERE q."Ordinal" = 1 OR q."Through" <= {FoundationMetadataLimits.MessageContentBytes}
            )
            SELECT page.*, CAST(NULL AS TEXT) AS "Reference", false AS "Birth" FROM page ORDER BY page."Id"
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*target-bytes*/", TargetBytes, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<TargetRow>(query).ToArrayAsync(token);
    }

    internal override Task<TargetRow?> ReadTargetAsync(KernelDb db, string tenant, string target, CancellationToken token) =>
        db.Database.SqlQuery<TargetRow>($"""
            SELECT t."Id", t."Slot", t."Revision", t."EventId", t."Key", t."Payload", t."Authority",
                t."Reference", EXISTS (SELECT 1 FROM "elsa_engine_root" b WHERE b."Tenant" = t."Tenant"
                    AND b."Reference" = t."Reference" AND b."Fingerprint" = t."BirthFingerprint" AND b."Creation" = 1) AS "Birth"
            FROM "elsa_engine_event_start_target" t
            WHERE t."Tenant" = {tenant} AND t."Id" = {target}
            """).SingleOrDefaultAsync(token);

    internal override Task<SettlementRow?> CheckTargetAsync(KernelDb db, string tenant, string id, bool lockRow, CancellationToken token)
    {
        FormattableString query = $"""
            WITH selected AS MATERIALIZED (
                SELECT t."Tenant", t."Id", t."Authority", t."Reference", t."Intent", t."BirthFingerprint"
                FROM "elsa_engine_event_start_target" t
                WHERE t."Tenant" = {tenant} AND t."Id" = {id} /*lock-target*/
            )
            SELECT target."Id", target."Authority", target."Reference", target."Intent",
                EXISTS (SELECT 1 FROM "elsa_engine_root" b
                    WHERE b."Tenant" = target."Tenant" AND b."Reference" = target."Reference"
                        AND b."Fingerprint" = target."BirthFingerprint" AND b."Creation" = 1) AS "Birth"
            FROM selected target
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*lock-target*/", LockTarget(lockRow), StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<SettlementRow>(query).SingleOrDefaultAsync(token);
    }

    internal override Task<int> SettleAsync(KernelDb db, string tenant, string id, PreparedRootStart stage, string intent, CancellationToken token)
    {
        FormattableString query = $"""
            UPDATE "elsa_engine_event_start_target"
            SET "Reference" = {stage.Reference}, "Intent" = {intent}, "BirthFingerprint" = {stage.Fingerprint},
                "Authority" = NULL, "Payload" = NULL /*event-start-receipt*/
            WHERE "Tenant" = {tenant} AND "Id" = {id} AND "Reference" IS NULL
                AND EXISTS (SELECT 1 FROM "elsa_engine_root" b WHERE b."Tenant" = {tenant} AND b."Reference" = {stage.Reference}
                    AND b."Actor" = {stage.Actor} AND b."Partition" = {stage.Partition} AND b."Creation" = 1
                    AND b."Creator" = {"root:" + stage.Actor} AND b."Fingerprint" = {stage.Fingerprint})
            """;
        var deadline = FormattableString.Invariant($""", "ReceiptUntil" = {Greatest}("ReceiptUntil", {Clock} + {ReplayWindowMilliseconds})""");
        query = FormattableStringFactory.Create(query.Format.Replace("/*event-start-receipt*/", deadline, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.ExecuteSqlInterpolatedAsync(query, token);
    }

    // A target's ID is bound to its publisher's origin, checkpoint revision and effect ordinal.
    // Capture ran in that fenced checkpoint, so even after its publication receipt expires a later turn
    // cannot recreate this entitlement. Missing targets are refused, including under the final birth lock.
    internal override Task<int> PruneSettledAsync(KernelDb db, string tenant,
        CancellationToken token)
    {
        FormattableString query = $"""
            WITH cutoff AS MATERIALIZED (SELECT /*event-start-clock*/ AS "Now"),
                expired AS MATERIALIZED (
                    SELECT "Id" FROM "elsa_engine_event_start_target"
                    WHERE "Tenant" = {tenant} AND "Reference" IS NOT NULL AND "ReceiptUntil" < (SELECT "Now" FROM cutoff)
                    ORDER BY "ReceiptUntil", "Id" LIMIT {PageSize}
                )
            DELETE FROM "elsa_engine_event_start_target"
            WHERE "Tenant" = {tenant} AND "Reference" IS NOT NULL AND "Id" IN (SELECT "Id" FROM expired)
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*event-start-clock*/", Clock, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.ExecuteSqlInterpolatedAsync(query, token);
    }

    internal override Task<bool> ConfirmDrainedAsync(KernelDb db, string tenant, string slot, long revision, CancellationToken token)
    {
        return db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_event_start_slot" WHERE "Tenant" = {tenant} AND "Slot" = {slot} AND "Revision" > {revision})
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_start_target"
                    WHERE "Tenant" = {tenant} AND "Slot" = {slot} AND "Revision" = {revision} AND "Reference" IS NULL)
                AND NOT EXISTS (SELECT 1 FROM "elsa_engine_event_start_page"
                    WHERE "Tenant" = {tenant} AND "Slot" = {slot} AND "Revision" = {revision}) AS "Value"
            """).SingleAsync(token);
    }

    internal override Task<long> ReadPendingTailAsync(KernelDb db, string tenant, CancellationToken token) =>
        db.Database.SqlQuery<long>($"""
            SELECT coalesce(max("Ordinal"), 0) AS "Value" FROM "elsa_engine_event_start_target" WHERE "Tenant" = {tenant} AND "Reference" IS NULL
            """).SingleAsync(token);

    internal override Task<ScanRow[]> ReadPendingPageAsync(KernelDb db, string tenant, long after, long through, int limit, CancellationToken token)
    {
        FormattableString query = $"""
            WITH sized AS MATERIALIZED (
                SELECT "Ordinal", /*target-bytes*/ AS "Bytes" FROM "elsa_engine_event_start_target"
                WHERE "Tenant" = {tenant} AND "Reference" IS NULL AND "Ordinal" > {after} AND "Ordinal" <= {through}
                ORDER BY "Ordinal" LIMIT {limit}
            ), quoted AS MATERIALIZED (
                SELECT "Ordinal", sum("Bytes") OVER (ORDER BY "Ordinal") AS "Through",
                    row_number() OVER (ORDER BY "Ordinal") AS "Position" FROM sized
            ), page AS MATERIALIZED (
                SELECT t."Ordinal", t."Id", t."Slot", t."Revision", t."EventId", t."Key", t."Payload", t."Authority"
                FROM quoted q JOIN "elsa_engine_event_start_target" t ON t."Tenant" = {tenant} AND t."Ordinal" = q."Ordinal"
                WHERE q."Position" = 1 OR q."Through" <= {FoundationMetadataLimits.MessageContentBytes}
            )
            SELECT page.* FROM page ORDER BY page."Ordinal"
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*target-bytes*/", TargetBytes, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<ScanRow>(query).ToArrayAsync(token);
    }

    internal override Task<int> StageMatchesAsync(KernelDb db, string occurrence, string tenant, string key, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_start_page" ("Occurrence", "Tenant", "Key", "Slot", "Node", "Revision", "Authority")
            SELECT {occurrence}, r."Tenant", r."Key", r."Slot", r."Node", slots."Revision", r."Authority"
            FROM "elsa_engine_event_start_registration" r
            JOIN "elsa_engine_event_start_slot" slots ON slots."Tenant" = r."Tenant" AND slots."Slot" = r."Slot"
            WHERE r."Tenant" = {tenant} AND r."Key" = {key}
            """, token);

    internal override Task<bool> HasStagedMatchesAsync(KernelDb db, string occurrence, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "elsa_engine_event_start_page" WHERE "Occurrence" = {occurrence}) AS "Value"
            """).SingleAsync(token);

    internal override Task<List<MatchRow>> ReadStagedPageAsync(KernelDb db, string occurrence, CancellationToken token) =>
        db.Database.SqlQuery<MatchRow>($"""
            SELECT "Slot", "Node", "Revision", CAST(octet_length("Authority") AS BIGINT) AS "Bytes"
            FROM "elsa_engine_event_start_page" WHERE "Occurrence" = {occurrence}
            ORDER BY "Slot", "Node" LIMIT {InMemoryStore.ParkPageLimit + 1}
            """).ToListAsync(token);

    internal override Task<int> DeleteStagedPageAsync(KernelDb db, string occurrence, string lastSlot, string lastNode, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_event_start_page"
            WHERE "Occurrence" = {occurrence} AND ("Slot", "Node") <= ({lastSlot}, {lastNode})
            """, token);

    internal override Task DiscardStagedAsync(KernelDb db, string occurrence, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_event_start_page" WHERE "Occurrence" = {occurrence}
            """, token);
}

/// <summary>
/// The PostgreSQL authored Event start statements: the shared text, with octet sizes, the wall clock, a transaction advisory
/// lock per slot, the event-key locks, a row lock on the checked target, and <c>jsonb_to_recordset</c> rows.
/// </summary>
internal sealed class PostgresStartTargetStatements : CommonStartTargetStatements
{
    internal static readonly PostgresStartTargetStatements Instance = new();

    private PostgresStartTargetStatements() { }

    private protected override string AuthorityBytes => """octet_length(r."Authority")::bigint""";

    private protected override string TargetBytes => """octet_length("Authority")::bigint + coalesce(octet_length("Payload"), 0)""";

    private protected override string Clock => "floor(extract(epoch from clock_timestamp()) * 1000)::bigint";

    private protected override string Greatest => "greatest";

    private protected override string SelectedTable =>
        """jsonb_to_recordset({0}::jsonb) selected("Slot" text, "Node" text, "Revision" bigint, "Id" text)""";

    private protected override string PayloadParameter => "{4}::text";

    private protected override string LockTarget(bool lockRow) => lockRow ? "FOR UPDATE OF t" : "";

    internal override Task LockSlotAsync(KernelDb db, string tenant, string slot, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({tenant + "_" + slot} COLLATE "C", 558160543))
            """, token);

    internal override async Task LockKeysAsync(KernelDb db, string tenant, string slot, IEnumerable<string> published, CancellationToken token)
    {
        var keys = await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT r."Key" AS "Value" FROM "elsa_engine_event_start_registration" r
            WHERE r."Tenant" = {tenant} AND r."Slot" = {slot}
            """).ToArrayAsync(token);
        var all = keys.Concat(published).Distinct(StringComparer.Ordinal).ToArray();
        if (all.Length != 0) await RootAdmissionStatements.For(db).LockKeysAsync(db, all, token);
    }

    internal override Task<int> InsertRegistrationsAsync(KernelDb db, string tenant, string slot, string envelope, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_start_registration" ("Tenant", "Slot", "Ordinal", "Node", "Key", "Authority")
            SELECT {tenant}, {slot}, row."Ordinal", row."Node", row."Key", row."Authority"
            FROM jsonb_to_recordset({envelope}::jsonb) row("Ordinal" integer, "Node" text, "Key" text, "Authority" text)
            """, token);
}

/// <summary>
/// The SQLite authored Event start statements: the shared text, with blob sizes, the root clock, <c>json_each</c> rows, and
/// the slot, keys and target held by the write transaction.
/// </summary>
internal sealed class SqliteStartTargetStatements : CommonStartTargetStatements
{
    internal static readonly SqliteStartTargetStatements Instance = new();

    private SqliteStartTargetStatements() { }

    private protected override string AuthorityBytes => """length(CAST(r."Authority" AS BLOB))""";

    private protected override string TargetBytes =>
        """length(CAST("Authority" AS BLOB)) + coalesce(length(CAST("Payload" AS BLOB)), 0)""";

    private protected override string Clock => SqliteCommitDialect.MillisecondClock;

    private protected override string Greatest => "max";

    private protected override string SelectedTable => """
        (SELECT json_extract(value, '$.Slot') AS "Slot", json_extract(value, '$.Node') AS "Node",
            json_extract(value, '$.Revision') AS "Revision", json_extract(value, '$.Id') AS "Id" FROM json_each({0})) selected
        """;

    private protected override string PayloadParameter => "{4}";

    private protected override string LockTarget(bool lockRow) => "";

    internal override Task LockSlotAsync(KernelDb db, string tenant, string slot, CancellationToken token) => Task.CompletedTask;

    internal override Task LockKeysAsync(KernelDb db, string tenant, string slot, IEnumerable<string> published, CancellationToken token) => Task.CompletedTask;

    internal override Task<int> InsertRegistrationsAsync(KernelDb db, string tenant, string slot, string envelope, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "elsa_engine_event_start_registration" ("Tenant", "Slot", "Ordinal", "Node", "Key", "Authority")
            SELECT {tenant}, {slot}, json_extract(row.value, '$.Ordinal'), json_extract(row.value, '$.Node'), json_extract(row.value, '$.Key'), json_extract(row.value, '$.Authority')
            FROM json_each({envelope}) row
            """, token);
}
