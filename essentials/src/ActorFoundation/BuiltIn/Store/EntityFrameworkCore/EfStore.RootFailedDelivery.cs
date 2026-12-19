using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private sealed record FailedDeliveryRow(string Id, long Scope, long Sequence, long Bytes, string Kind,
        string? Header, string? Payload, string? Sender, long Due, long? KeepUntil, string Target, int Partition, string Reference);

    internal async Task<bool> CanRetryParkDeliveryAsync(string tenant, string reference, FoundationParkMark mark, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesFailedDeliveryRecovery) return false;
        await using var pin = await BeginPinnedRootOperationAsync(db, token);
        if (await ReadFailedParkDeliveryAsync(db, tenant, reference, mark, token) is not { } failed) return false;
        var (fits, kept) = await ParkCheckpointStatements.For(db).ReadKeptFactsAsync(db, failed.Target, failed.Partition,
            recover: true, clear: false, omitsPinnedJob: false, token);
        return fits && FitsRetryPage(kept, failed);
    }

    internal static bool FitsRetryPage(IEnumerable<KeptRow> kept, FoundationFailedParkDelivery failed)
    {
        var arrivals = kept.Where(row => row.KeptBy == (short)ParkKeepReason.Arrived).ToArray();
        return arrivals.Length < InMemoryStore.ParkPageLimit &&
            (arrivals.Length == 0 || arrivals.Sum(row => row.Bytes) + failed.Bytes <= ParkRecoveryCredit.LimitBytes);
    }

    // Sample all consumed kinds before qualifying one envelope. Do not select a convenient row
    // out of a failed batch, a held caller, a creator, or a store-specific control.
    internal static async Task<FoundationFailedParkDelivery?> ReadFailedParkDeliveryAsync(KernelDb db, string? tenant,
        string? reference, FoundationParkMark mark, CancellationToken token, string? actor = null)
    {
        if (!db.UsesFailedDeliveryRecovery) return null;
        var postgres = db.Database.IsNpgsql();
        var body = postgres
            ? """
              CASE WHEN m."FoundationSelfContent" IS NULL THEN m."Payload"
                  ELSE m."Payload" || chr(10) || encode(m."FoundationSelfContent", 'base64') END
              """
            : """m."Payload" """;
        var binaryBytes = postgres ? """ + COALESCE(octet_length(m."FoundationSelfContent"), 0)""" : "";
        FormattableString query = $"""
            WITH parked AS (
                SELECT b."Actor", b."Partition", b."Reference"
                FROM "FoundationRootBirths" b JOIN "Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                    AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
                WHERE (b."Actor" = {actor} OR (CAST({actor} AS text) IS NULL AND b."Tenant" = {tenant} AND b."Reference" = {reference}))
                    AND b."Creation" = 1 AND NOT i."Retired"
                    AND i."Status" = {(int)InstanceStatus.Faulted} AND NOT i."Suspended" AND i."FoundationParkClearing" IS NULL
                    AND i."FoundationParkAt" = {mark.At} AND i."FoundationParkRevision" = {mark.Revision}
            ), sample AS MATERIALIZED (
                SELECT m."Id", m."InboxScope", m."Seq", m."Target", m."Partition", p."Reference",
                    CAST(octet_length(m."Id") AS bigint) + octet_length(m."Kind") + COALESCE(octet_length(m."Start"), 0)
                    + COALESCE(octet_length(m."Payload"), 0) /*binary-bytes*/ AS "Bytes"
                FROM "Messages" m JOIN parked p ON m."Target" = p."Actor" AND m."Partition" = p."Partition"
                WHERE m."Done" AND m."EventMatch" IS NULL AND m."FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
                LIMIT 2
            )
            SELECT m."Id", m."InboxScope" AS "Scope", m."Seq" AS "Sequence", sample."Bytes", m."Kind",
                m."Start" AS "Header", /*body*/ AS "Payload", m."Sender", m."Due", m."KeepUntil", m."Target", m."Partition", sample."Reference"
            FROM sample JOIN "Messages" m ON m."Id" = sample."Id" AND m."InboxScope" = sample."InboxScope"
                AND m."Target" = sample."Target" AND m."Partition" = sample."Partition" AND m."EventMatch" IS NULL
            WHERE (SELECT COUNT(*) FROM sample) = 1 AND sample."Bytes" <= {RootContentBytes}
                AND m."ReplyTo" IS NULL AND m."JobGeneration" = 0
                AND m."InboxScope" IN ({InboxKey.FoundationOccurrenceScope}, {RootSelfScope})
            """;
        var sql = query.Format.Replace("/*body*/", body, StringComparison.Ordinal)
            .Replace("/*binary-bytes*/", binaryBytes, StringComparison.Ordinal);
        var row = await db.Database.SqlQuery<FailedDeliveryRow>(FormattableStringFactory.Create(sql, query.GetArguments()))
            .SingleOrDefaultAsync(token);
        if (row is null) return null;

        RootAdmissionWire.StoredDirect? external = null;
        if (row.Scope == RootSelfScope)
        {
            if (row.Header is not null || row.KeepUntil is not null ||
                row.Kind is not (RootSelfWire or RootSelfTimerWire) || row.Payload is null)
                return null;
        }
        else
        {
            if (row.Header is not { } header || row.Sender is not null || row.KeepUntil is null ||
                PostgresRootAdmission.IsHeldDirect(header) || !PostgresRootAdmission.IsStoredDirect(header))
                return null;

            // The original wire identity must still match the bound root and occurrence.
            try
            {
                var decoded = PostgresRootAdmission.InspectReplayableDirectHeader(
                    db, header, row.Reference, row.Id, row.Kind, row.Due);
                if (decoded.ScheduleControl is not null) return null;
                external = decoded;
            }
            catch (Exception exception) when (exception is StoreException or System.Text.Json.JsonException)
            {
                // A failed envelope can still be discarded using the existing Resume command.
                return null;
            }
        }

        return new(row.Id, row.Scope, row.Sequence, row.Bytes,
            FoundationRootCreator.OperationDigest(DurableKeyJson.Write(row)),
            external?.EventWait?.Key, external?.EventWait?.Wait, external?.Operation, row.Target, row.Partition);
    }

    internal static async Task<bool> ReleaseFailedParkDeliveryAsync(KernelDb db, FoundationFailedParkDelivery input,
        long generation, long until, CancellationToken token)
    {
        long? keepUntil = input.Scope == RootSelfScope ? null : until;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "Messages" SET "Done" = false, "FoundationKeptBy" = NULL, "Seen" = 0, "Trial" = 0, "Attempts" = 0,
                "FoundationReleasedBy" = {generation}, "KeepUntil" = {keepUntil}
            WHERE "Target" = {input.Target} AND "Partition" = {input.Partition} AND "Id" = {input.Id}
                AND "InboxScope" = {input.Scope} AND "Seq" = {input.Sequence} AND "EventMatch" IS NULL
                AND "Done" AND "FoundationKeptBy" = {(short)ParkKeepReason.Consumed}
            """, token) == 1;
    }

    internal const string SkippedParkEventTable = "FoundationParkSkippedEvents";

    internal static string SkippedParkEventColumns(bool sqlite)
    {
        var collation = sqlite ? "BINARY" : "\"C\"";
        return $"""
            "Reference" text COLLATE {collation} NOT NULL REFERENCES "FoundationRootBirths" ("Reference"),
            "Key" text COLLATE {collation} NOT NULL,
            "Wait" text COLLATE {collation} NOT NULL,
            "Event" text COLLATE {collation} NOT NULL,
            PRIMARY KEY ("Reference", "Key", "Wait", "Event")
            """;
    }

    internal static async Task RememberSkippedParkEventAsync(KernelDb db, string reference, FoundationFailedParkDelivery input,
        CancellationToken token)
    {
        if (input is not { EventKey: { } key, EventWait: { } wait, EventId: { } id }) return;
        var digest = FoundationRootCreator.OperationDigest(id);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "FoundationParkSkippedEvents" ("Reference", "Key", "Wait", "Event")
            VALUES ({reference}, {key}, {wait}, {digest}) ON CONFLICT DO NOTHING
            """, token);
    }

    internal static async Task<HashSet<(string Reference, string Wait)>> ReadSkippedParkEventWaitsAsync(KernelDb db,
        string key, string eventId, string[] references, CancellationToken token)
    {
        if (!db.UsesFailedDeliveryRecovery || references.Length == 0) return [];
        var digest = FoundationRootCreator.OperationDigest(eventId);
        FormattableString query = db.Database.IsNpgsql() ? (FormattableString)$"""
            SELECT "Reference", "Wait" FROM "FoundationParkSkippedEvents"
            WHERE "Reference" = ANY({references}) AND "Key" = {key} AND "Event" = {digest}
            """ : $"""
            SELECT "Reference", "Wait" FROM "FoundationParkSkippedEvents"
            WHERE "Reference" IN (SELECT value FROM json_each({Json.Write(references)})) AND "Key" = {key} AND "Event" = {digest}
            """;
        var rows = await db.Database.SqlQuery<SkippedEventWait>(query).ToListAsync(token);
        return rows.Select(row => (row.Reference, row.Wait)).ToHashSet();
    }

    private sealed record SkippedEventWait(string Reference, string Wait);

    internal static async Task ClearSkippedParkEventsAsync(KernelDb db, string reference, CancellationToken token)
    {
        if (!db.UsesFailedDeliveryRecovery) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "FoundationParkSkippedEvents" WHERE "Reference" = {reference}
            """, token);
    }
}
