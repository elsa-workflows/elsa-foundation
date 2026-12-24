using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootEventStarts;

namespace Kernel.EntityFramework;

/// <summary>
/// The authored Event start statements PostgreSQL and SQLite share: both run the same text, bound to their own source by the
/// caller. Each engine supplies its byte sizes, clock, the larger-of function, the target lock, the slot and key locks, and how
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

    internal override Task<SlotState> ReadSlotAsync(KernelDb db, string tenant, string slot,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<SlotState>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            SELECT source."SourceReady", s."Revision", s."Fingerprint" FROM source
            LEFT JOIN "FoundationEventStartSlots" s ON source."SourceReady" AND s."Tenant" = {tenant} AND s."Slot" = {slot}
            """, bind)).SingleAsync(token);

    internal override Task<int> UpsertSlotAsync(KernelDb db, string tenant, string slot, long revision, string fingerprint,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
                WITH source AS MATERIALIZED (/*event-start-source*/)
                INSERT INTO "FoundationEventStartSlots" ("Tenant", "Slot", "Revision", "Fingerprint")
                SELECT {tenant}, {slot}, {revision}, {fingerprint} FROM source WHERE "SourceReady"
                ON CONFLICT ("Tenant", "Slot") DO UPDATE SET "Revision" = excluded."Revision", "Fingerprint" = excluded."Fingerprint"
                WHERE "FoundationEventStartSlots"."Revision" < excluded."Revision"
                """, bind), token);

    internal override Task<int> DeleteRegistrationsAsync(KernelDb db, string tenant, string slot,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            DELETE FROM "FoundationEventStartRegistrations" WHERE "Tenant" = {tenant} AND "Slot" = {slot}
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<List<MatchRow>> FindMatchesAsync(KernelDb db, string tenant, string key, int limit,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var quote = Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            , matches AS MATERIALIZED (
                SELECT r."Slot", r."Node", slots."Revision", /*authority-bytes*/ AS "Bytes"
                FROM "FoundationEventStartRegistrations" r
                JOIN "FoundationEventStartSlots" slots ON slots."Tenant" = r."Tenant" AND slots."Slot" = r."Slot"
                WHERE r."Tenant" = {tenant} AND r."Key" = {key} AND (SELECT "SourceReady" FROM source)
                ORDER BY r."Slot", r."Node" LIMIT {limit}
            )
            SELECT source."SourceReady", matches.* FROM source LEFT JOIN matches ON true
            ORDER BY matches."Slot", matches."Node"
            """, bind);
        quote = FormattableStringFactory.Create(quote.Format.Replace("/*authority-bytes*/", AuthorityBytes, StringComparison.Ordinal),
            quote.GetArguments());
        return db.Database.SqlQuery<MatchRow>(quote).ToListAsync(token);
    }

    internal override Task<int> InsertMatchesAsync(KernelDb db, string identities, string tenant, string key, string eventId,
        string? packedPayload, long publicationUntil, string? stagedOccurrence, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        var receiptColumn = db.UsesRootEventStartReceipts ? """, "ReceiptUntil" """ : "";
        var receiptValue = db.UsesRootEventStartReceipts ? ", {5}" : "";
        var matchedRows = stagedOccurrence is null ? """
            JOIN "FoundationEventStartRegistrations" r
                ON r."Tenant" = {1} AND r."Slot" = selected."Slot" AND r."Node" = selected."Node" AND r."Key" = {2}
            JOIN "FoundationEventStartSlots" slots ON slots."Tenant" = r."Tenant" AND slots."Slot" = r."Slot"
                AND slots."Revision" = selected."Revision"
            """ : """
            JOIN "FoundationPagedEventStarts" r ON r."Occurrence" = {6} AND r."Tenant" = {1}
                AND r."Slot" = selected."Slot" AND r."Node" = selected."Node" AND r."Key" = {2} AND r."Revision" = selected."Revision"
            """;
        object?[] parameters = [identities, tenant, key, eventId, packedPayload];
        if (db.UsesRootEventStartReceipts) parameters = [.. parameters, publicationUntil];
        if (stagedOccurrence is not null) parameters = [.. parameters, stagedOccurrence];
        var insert = FormattableStringFactory.Create($$"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            INSERT INTO "FoundationEventStartTargets" ("Tenant", "Id", "Slot", "Node", "Revision", "Key", "EventId", "Authority", "Payload"{{receiptColumn}})
            SELECT r."Tenant", selected."Id", r."Slot", r."Node", selected."Revision", r."Key", {3}, r."Authority", {{PayloadParameter}}{{receiptValue}}
            FROM {{SelectedTable}} {{matchedRows}}
            WHERE (SELECT "SourceReady" FROM source)
            """, parameters);
        return db.Database.ExecuteSqlInterpolatedAsync(Bind(insert, bind), token);
    }

    internal override Task<TargetRow[]> ListTargetsAsync(KernelDb db, string tenant, string? after,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var query = Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/), sized AS MATERIALIZED (
                SELECT "Id", /*target-bytes*/ AS "Bytes" FROM "FoundationEventStartTargets"
                WHERE "Tenant" = {tenant} AND "Id" > {after ?? ""} AND "Reference" IS NULL
                    AND (SELECT "SourceReady" FROM source)
                ORDER BY "Id" LIMIT {PageSize}
            ), quoted AS MATERIALIZED (
                SELECT "Id", sum("Bytes") OVER (ORDER BY "Id") AS "Through",
                    row_number() OVER (ORDER BY "Id") AS "Ordinal" FROM sized
            ), page AS MATERIALIZED (
                SELECT t."Id", t."Slot", t."Revision", t."EventId", t."Key", t."Payload", t."Authority"
                FROM quoted q JOIN "FoundationEventStartTargets" t ON t."Tenant" = {tenant} AND t."Id" = q."Id"
                WHERE q."Ordinal" = 1 OR q."Through" <= {FoundationMetadataLimits.MessageContentBytes}
            )
            SELECT source."SourceReady", page.*, CAST(NULL AS TEXT) AS "Reference", false AS "Birth"
            FROM source LEFT JOIN page ON true ORDER BY page."Id"
            """, bind);
        query = FormattableStringFactory.Create(query.Format.Replace("/*target-bytes*/", TargetBytes, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<TargetRow>(query).ToArrayAsync(token);
    }

    internal override Task<TargetRow> ReadTargetAsync(KernelDb db, string tenant, string target,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<TargetRow>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            SELECT source."SourceReady", t."Id", t."Slot", t."Revision", t."EventId", t."Key", t."Payload", t."Authority",
                t."Reference", EXISTS (SELECT 1 FROM "FoundationRootBirths" b WHERE b."Tenant" = t."Tenant"
                    AND b."Reference" = t."Reference" AND b."Fingerprint" = t."BirthFingerprint" AND b."Creation" = 1) AS "Birth"
            FROM source LEFT JOIN "FoundationEventStartTargets" t ON source."SourceReady" AND t."Tenant" = {tenant} AND t."Id" = {target}
            """, bind)).SingleAsync(token);

    internal override Task<SettlementRow> CheckTargetAsync(KernelDb db, string tenant, string id, bool lockRow,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*event-start-source*/), selected AS MATERIALIZED (
                SELECT t."Tenant", t."Id", t."Authority", t."Reference", t."Intent", t."BirthFingerprint"
                FROM "FoundationEventStartTargets" t
                WHERE t."Tenant" = {tenant} AND t."Id" = {id} AND (SELECT "SourceReady" FROM source) /*lock-target*/
            )
            SELECT source."SourceReady", target."Id", target."Authority", target."Reference", target."Intent",
                EXISTS (SELECT 1 FROM "FoundationRootBirths" b
                    WHERE b."Tenant" = target."Tenant" AND b."Reference" = target."Reference"
                        AND b."Fingerprint" = target."BirthFingerprint" AND b."Creation" = 1) AS "Birth"
            FROM source LEFT JOIN selected target ON true
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*lock-target*/", LockTarget(lockRow), StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<SettlementRow>(Bind(query, bind)).SingleAsync(token);
    }

    internal override Task<int> SettleAsync(KernelDb db, string tenant, string id, PreparedRootStart stage, string intent,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            UPDATE "FoundationEventStartTargets"
            SET "Reference" = {stage.Reference}, "Intent" = {intent}, "BirthFingerprint" = {stage.Fingerprint},
                "Authority" = NULL, "Payload" = NULL /*event-start-receipt*/
            WHERE "Tenant" = {tenant} AND "Id" = {id} AND "Reference" IS NULL AND (SELECT "SourceReady" FROM source)
                AND EXISTS (SELECT 1 FROM "FoundationRootBirths" b WHERE b."Tenant" = {tenant} AND b."Reference" = {stage.Reference}
                    AND b."Actor" = {stage.Actor} AND b."Partition" = {stage.Partition} AND b."Creation" = 1
                    AND b."Creator" = {"root:" + stage.Actor} AND b."Fingerprint" = {stage.Fingerprint})
            """;
        var deadline = db.UsesRootEventStartReceipts
            ? FormattableString.Invariant($""", "ReceiptUntil" = {Greatest}("ReceiptUntil", {Clock} + {ReplayWindowMilliseconds})""")
            : "";
        query = FormattableStringFactory.Create(query.Format.Replace("/*event-start-receipt*/", deadline, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.ExecuteSqlInterpolatedAsync(Bind(query, bind), token);
    }

    // A target's ID is bound to its publisher's origin, checkpoint revision and effect ordinal.
    // Capture ran in that fenced checkpoint, so even after its publication receipt expires a later turn
    // cannot recreate this entitlement. Missing targets are refused, including under the final birth lock.
    internal override Task<int> PruneSettledAsync(KernelDb db, string tenant, Func<FormattableString, FormattableString>? bind,
        CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*event-start-source*/),
                cutoff AS MATERIALIZED (SELECT /*event-start-clock*/ AS "Now"),
                expired AS MATERIALIZED (
                    SELECT "Id" FROM "FoundationEventStartTargets"
                    WHERE "Tenant" = {tenant} AND "Reference" IS NOT NULL AND "ReceiptUntil" < (SELECT "Now" FROM cutoff)
                        AND (SELECT "SourceReady" FROM source)
                    ORDER BY "ReceiptUntil", "Id" LIMIT {PageSize}
                )
            DELETE FROM "FoundationEventStartTargets"
            WHERE "Tenant" = {tenant} AND "Reference" IS NOT NULL AND "Id" IN (SELECT "Id" FROM expired)
            """;
        query = FormattableStringFactory.Create(query.Format.Replace("/*event-start-clock*/", Clock, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.ExecuteSqlInterpolatedAsync(Bind(query, bind), token);
    }

    internal override Task<bool> ConfirmDrainedAsync(KernelDb db, string tenant, string slot, long revision,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        FormattableString query = $"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            SELECT "SourceReady" AND EXISTS (SELECT 1 FROM "FoundationEventStartSlots" WHERE "Tenant" = {tenant}
                    AND "Slot" = {slot} AND "Revision" > {revision})
                AND NOT EXISTS (SELECT 1 FROM "FoundationEventStartTargets" WHERE "Tenant" = {tenant}
                    AND "Slot" = {slot} AND "Revision" = {revision} AND "Reference" IS NULL)
                /*staged*/ AS "Value"
            FROM source
            """;
        var extra = db.UsesRootPagedPublicEvents ? """
            AND NOT EXISTS (SELECT 1 FROM "FoundationPagedEventStarts" WHERE "Tenant" = {0} AND "Slot" = {1} AND "Revision" = {2})
            """ : "";
        // Use the first slot and revision's exact values, independently of the provider's parameter deduplication.
        query = FormattableStringFactory.Create(query.Format.Replace("/*staged*/", extra, StringComparison.Ordinal), query.GetArguments());
        return db.Database.SqlQuery<bool>(Bind(query, bind)).SingleAsync(token);
    }

    internal override Task<ScanTail> ReadPendingTailAsync(KernelDb db, string tenant,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<ScanTail>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/), tail AS (
                SELECT "Ordinal" FROM "FoundationEventStartTargets"
                WHERE "Tenant" = {tenant} AND "Reference" IS NULL AND (SELECT "SourceReady" FROM source)
                ORDER BY "Ordinal" DESC LIMIT 1
            )
            SELECT source."SourceReady", tail."Ordinal" FROM source LEFT JOIN tail ON true
            """, bind)).SingleAsync(token);

    internal override Task<ScanRow[]> ReadPendingPageAsync(KernelDb db, string tenant, long after, long through, int limit,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var query = Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/), sized AS MATERIALIZED (
                SELECT "Ordinal", /*target-bytes*/ AS "Bytes" FROM "FoundationEventStartTargets"
                WHERE "Tenant" = {tenant} AND "Reference" IS NULL AND "Ordinal" > {after} AND "Ordinal" <= {through}
                    AND (SELECT "SourceReady" FROM source)
                ORDER BY "Ordinal" LIMIT {limit}
            ), quoted AS MATERIALIZED (
                SELECT "Ordinal", sum("Bytes") OVER (ORDER BY "Ordinal") AS "Through",
                    row_number() OVER (ORDER BY "Ordinal") AS "Position" FROM sized
            ), page AS MATERIALIZED (
                SELECT t."Ordinal", t."Id", t."Slot", t."Revision", t."EventId", t."Key", t."Payload", t."Authority"
                FROM quoted q JOIN "FoundationEventStartTargets" t ON t."Tenant" = {tenant} AND t."Ordinal" = q."Ordinal"
                WHERE q."Position" = 1 OR q."Through" <= {FoundationMetadataLimits.MessageContentBytes}
            )
            SELECT source."SourceReady", page.* FROM source LEFT JOIN page ON true ORDER BY page."Ordinal"
            """, bind);
        query = FormattableStringFactory.Create(query.Format.Replace("/*target-bytes*/", TargetBytes, StringComparison.Ordinal),
            query.GetArguments());
        return db.Database.SqlQuery<ScanRow>(query).ToArrayAsync(token);
    }

    internal override Task<int> StageMatchesAsync(KernelDb db, string occurrence, string tenant, string key,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            INSERT INTO "FoundationPagedEventStarts" ("Occurrence", "Tenant", "Key", "Slot", "Node", "Revision", "Authority")
            SELECT {occurrence}, r."Tenant", r."Key", r."Slot", r."Node", slots."Revision", r."Authority"
            FROM "FoundationEventStartRegistrations" r
            JOIN "FoundationEventStartSlots" slots ON slots."Tenant" = r."Tenant" AND slots."Slot" = r."Slot"
            WHERE r."Tenant" = {tenant} AND r."Key" = {key} AND (SELECT "SourceReady" FROM source)
            """, bind), token);

    internal override Task<StagedStatus> ReadStagedStatusAsync(KernelDb db, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<StagedStatus>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            SELECT "SourceReady", "SourceReady" AND EXISTS (
                SELECT 1 FROM "FoundationPagedEventStarts" WHERE "Occurrence" = {occurrence}) AS "HasMatches"
            FROM source
            """, bind)).SingleAsync(token);

    internal override Task<List<MatchRow>> ReadStagedPageAsync(KernelDb db, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.SqlQuery<MatchRow>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/), matches AS MATERIALIZED (
                SELECT "Slot", "Node", "Revision", CAST(octet_length("Authority") AS BIGINT) AS "Bytes"
                FROM "FoundationPagedEventStarts" WHERE "Occurrence" = {occurrence} AND (SELECT "SourceReady" FROM source)
                ORDER BY "Slot", "Node" LIMIT {InMemoryStore.ParkPageLimit + 1}
            )
            SELECT source."SourceReady", matches.* FROM source LEFT JOIN matches ON true ORDER BY matches."Slot", matches."Node"
            """, bind)).ToListAsync(token);

    internal override Task<int> DeleteStagedPageAsync(KernelDb db, string occurrence, string lastSlot, string lastNode,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            DELETE FROM "FoundationPagedEventStarts"
            WHERE "Occurrence" = {occurrence} AND ("Slot", "Node") <= ({lastSlot}, {lastNode})
                AND (SELECT "SourceReady" FROM source)
            """, bind), token);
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

    internal override async Task LockKeysAsync(KernelDb db, string tenant, string slot, IEnumerable<string> published,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var keys = await db.Database.SqlQuery<string>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            SELECT DISTINCT r."Key" AS "Value" FROM "FoundationEventStartRegistrations" r, source
            WHERE source."SourceReady" AND r."Tenant" = {tenant} AND r."Slot" = {slot}
            """, bind)).ToArrayAsync(token);
        var all = keys.Concat(published).Distinct(StringComparer.Ordinal).ToArray();
        if (all.Length != 0) await RootAdmissionStatements.For(db).LockKeysAsync(db, all, token);
    }

    internal override Task<bool> IsSourceReadyAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) =>
        db.Database.SqlQuery<bool>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            SELECT "SourceReady" AS "Value" FROM source
            """, bind)).SingleAsync(token);

    internal override Task<int> InsertRegistrationsAsync(KernelDb db, string tenant, string slot, string envelope,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/)
            INSERT INTO "FoundationEventStartRegistrations" ("Tenant", "Slot", "Node", "Key", "Authority")
            SELECT {tenant}, {slot}, row."Node", row."Key", row."Authority"
            FROM jsonb_to_recordset({envelope}::jsonb) row("Node" text, "Key" text, "Authority" text), source
            WHERE source."SourceReady"
            """, bind), token);

    // A ready source with zero staged rows is valid. A false source must roll back the ticket transition.
    internal override async Task<bool> DiscardStagedAsync(KernelDb db, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        (await db.Database.SqlQuery<bool>(Bind($"""
            WITH source AS MATERIALIZED (/*event-start-source*/), discarded AS (
                DELETE FROM "FoundationPagedEventStarts" WHERE "Occurrence" = {occurrence} AND (SELECT "SourceReady" FROM source)
            )
            SELECT "SourceReady" AS "Value" FROM source
            """, bind)).ToListAsync(token)).Single();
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

    private protected override string Clock => "/*sqlite-root-clock*/";

    private protected override string Greatest => "max";

    private protected override string SelectedTable => """
        (SELECT json_extract(value, '$.Slot') AS "Slot", json_extract(value, '$.Node') AS "Node",
            json_extract(value, '$.Revision') AS "Revision", json_extract(value, '$.Id') AS "Id" FROM json_each({0})) selected
        """;

    private protected override string PayloadParameter => "{4}";

    private protected override string LockTarget(bool lockRow) => "";

    internal override Task LockSlotAsync(KernelDb db, string tenant, string slot, CancellationToken token) => Task.CompletedTask;

    internal override Task LockKeysAsync(KernelDb db, string tenant, string slot, IEnumerable<string> published,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) => Task.CompletedTask;

    internal override Task<bool> IsSourceReadyAsync(KernelDb db, Func<FormattableString, FormattableString>? bind,
        CancellationToken token) => Task.FromResult(true);

    internal override Task<int> InsertRegistrationsAsync(KernelDb db, string tenant, string slot, string envelope,
        Func<FormattableString, FormattableString>? bind, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync(Bind($"""
            INSERT INTO "FoundationEventStartRegistrations" ("Tenant", "Slot", "Node", "Key", "Authority")
            SELECT {tenant}, {slot}, json_extract(row.value, '$.Node'), json_extract(row.value, '$.Key'), json_extract(row.value, '$.Authority')
            FROM json_each({envelope}) row
            """, bind), token);

    // The write transaction is the source, so it is always ready.
    internal override async Task<bool> DiscardStagedAsync(KernelDb db, string occurrence,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationPagedEventStarts" WHERE "Occurrence" = {occurrence}
            """, token);
        return true;
    }
}
