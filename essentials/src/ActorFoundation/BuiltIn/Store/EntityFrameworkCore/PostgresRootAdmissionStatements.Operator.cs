using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    internal override bool IsUnavailableSource(Exception error) => error is PostgresException postgres && IsUnavailableSelectedSchema(postgres);

    internal override bool IsProviderFailure(Exception error) => error is NpgsqlException;

    // NO KEY UPDATE remains compatible with receipt FKs.
    internal override Task<CreationAddress?> LockRootAddressAsync(KernelDb db, string tenant, string reference, CancellationToken token) =>
        db.Database.SqlQuery<CreationAddress>($"""
            SELECT "Actor" AS "Id", "Creation" FROM "FoundationRootBirths"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} FOR NO KEY UPDATE
            """).SingleOrDefaultAsync(token);

    internal override Task<string?> ReadOperatorReceiptAsync(KernelDb db, string tenant, string digest, long? marker, bool liveOnly,
        CancellationToken token) => liveOnly
        ? db.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM "FoundationOperatorReceipts"
            WHERE "Tenant" = {tenant} AND "Operation" = {digest} AND "Until" >= floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                AND ({marker}::bigint IS NULL OR pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = {marker})
            """).SingleOrDefaultAsync(token)
        : db.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM "FoundationOperatorReceipts" WHERE "Tenant" = {tenant} AND "Operation" = {digest}
                AND ({marker}::bigint IS NULL OR pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = {marker})
            """).SingleOrDefaultAsync(token);

    internal override Task<bool> IsAtHeldReplyLimitAsync(KernelDb db, CreationAddress address, int limit, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Messages"
                WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope}
                    AND "Target" = {address.Id} AND "Partition" = {new InstanceRef(address.Id).Partition}
                    AND NOT "Done" AND "ReplyTo" IS NOT NULL AND "Id" LIKE 'operator/%'
                OFFSET {limit - 1} LIMIT 1) AS "Value"
            """).SingleAsync(token);

    internal override async Task<long?> ClaimOperatorReceiptAsync(KernelDb db, string tenant, string digest, string reference,
        long windowMs, long? marker, CancellationToken token)
    {
        var receipt = await db.Database.SqlQuery<long>($"""
            INSERT INTO "FoundationOperatorReceipts" AS r ("Tenant","Operation","Reference","Until")
            SELECT {tenant},{digest},{reference},floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {windowMs}
            WHERE {marker}::bigint IS NULL OR pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = {marker}
            ON CONFLICT ("Tenant","Operation") DO UPDATE SET "Reference" = EXCLUDED."Reference",
                "Until" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {windowMs}
            WHERE r."Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint RETURNING "Until" AS "Value"
            """).ToListAsync(token);
        return receipt.Count == 0 ? null : receipt.Single();
    }

    internal override Task<int> EnqueueOperatorAsync(KernelDb db, RootOperatorRow row, long? marker, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("InboxScope", "Id", "Partition", "Target", "Kind", "Start", "Due", "KeepUntil", "Done", "Seen", "Attempts", "Trial", "ReplyTo")
            SELECT {InboxKey.FoundationOccurrenceScope}, {row.Id}, {row.Partition}, {row.Target}, {row.Kind}, {row.Header}, {row.Due}, {row.KeepUntil}, false, 0, 0, 0, {row.ReplyTo}
            WHERE {marker}::bigint IS NULL OR pg_catalog.to_regclass('"KernelStoreVersions"')::oid::bigint = {marker}
            """, token);

    internal override Task<EfStore.RetentionAdmissionTarget?> LockDeleteSelectionAsync(KernelDb db, CreationAddress address,
        string tenant, string reference, FoundationTerminalStamp mark, long? marker, CancellationToken token) =>
        db.Database.SqlQuery<EfStore.RetentionAdmissionTarget>($"""
            SELECT CASE WHEN {marker}::bigint IS NOT NULL THEN i."FoundationHeader" END AS "Header", i."Status"
            FROM "Instances" i
            WHERE i."Id" = {address.Id} AND i."FoundationTenant" = {tenant} AND i."FoundationReference" = {reference}
                AND i."Status" <> {(int)InstanceStatus.Running} AND NOT i."Retired"
                AND i."FoundationTerminalRevision" = {mark.Revision} AND i."FoundationTerminalAt" = {mark.At}
                AND ({marker}::bigint IS NULL OR EXISTS (SELECT 1 FROM pg_catalog.pg_class v
                    JOIN pg_catalog.pg_class source ON source.oid = i.tableoid AND source.relnamespace = v.relnamespace
                    WHERE v.oid::bigint = {marker} AND v.oid = pg_catalog.to_regclass('"KernelStoreVersions"')))
            FOR SHARE OF i
            """).SingleOrDefaultAsync(token);

    // The checkpoint stays shared-locked until the receipt and occurrence commit, so the Park cannot move underneath them.
    // A parked root carries no terminal mark until it ends.
    internal override async Task<bool> LockParkSelectionAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        FoundationParkMark mark, bool requireUnsuspended, CancellationToken token) =>
        (await db.Database.SqlQuery<long>($"""
            SELECT "Revision" AS "Value" FROM "Instances"
            WHERE "Id" = {address.Id} AND "Partition" = {new InstanceRef(address.Id).Partition}
                AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference} AND NOT "Retired"
                AND "Status" = {(int)InstanceStatus.Faulted} AND "FoundationParkAt" = {mark.At} AND "FoundationParkRevision" = {mark.Revision}
                AND "FoundationTerminalRevision" IS NULL AND (NOT {requireUnsuspended} OR NOT "Suspended")
            FOR SHARE
            """).ToListAsync(token)).Count == 1;

    internal override Task<bool> IsClearingParkAsync(KernelDb db, CreationAddress address, CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances" WHERE "Id" = {address.Id} AND "Partition" = {new InstanceRef(address.Id).Partition}
                AND "FoundationParkClearing" IS NOT NULL) AS "Value"
            """).SingleAsync(token);

    // A Park keeps the row's Suspended flag, so a root parked while suspended is found the same way.
    internal override async Task<bool> LockParkedRootAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        CancellationToken token) =>
        (await db.Database.SqlQuery<long>($"""
            SELECT "Revision" AS "Value" FROM "Instances"
            WHERE "Id" = {address.Id} AND "Partition" = {new InstanceRef(address.Id).Partition}
                AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference} AND NOT "Retired"
                AND "Status" = {(int)InstanceStatus.Faulted} AND "FoundationParkAt" IS NOT NULL AND "FoundationTerminalRevision" IS NULL
            FOR SHARE
            """).ToListAsync(token)).Count == 1;

    internal override Task<MessageEntity?> ReadDueOperatorAsync(KernelDb db, string tenant, string reference, CancellationToken token) =>
        db.Messages.FromSqlInterpolated($"""
            SELECT m.* FROM "Messages" m JOIN "FoundationRootBirths" b ON b."Actor" = m."Target" AND b."Partition" = m."Partition"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1
                AND m."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND m."Id" LIKE 'operator/%' AND NOT m."Done"
                AND m."Due" <= floor(extract(epoch from clock_timestamp()) * 1000)::bigint ORDER BY m."Seq" LIMIT 1
            """).AsNoTracking().SingleOrDefaultAsync(token);

    internal override Task<InstanceStatus?> ReadRootStatusAsync(KernelDb db, string tenant, string reference, CancellationToken token) =>
        db.Database.SqlQuery<InstanceStatus?>($"""
            SELECT i."Status" AS "Value"
            FROM "Instances" i JOIN "FoundationRootBirths" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1
                AND i."FoundationTenant" = b."Tenant" AND i."FoundationReference" = b."Reference"
            """).SingleOrDefaultAsync(token);

    internal override Task<int> SweepOperatorReceiptsAsync(KernelDb db, CancellationToken token) => db.Database.ExecuteSqlRawAsync("""
        DELETE FROM "FoundationOperatorReceipts" WHERE "Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint
        """, token);
}
