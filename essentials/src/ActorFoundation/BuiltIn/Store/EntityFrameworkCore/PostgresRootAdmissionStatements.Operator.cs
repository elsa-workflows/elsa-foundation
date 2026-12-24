using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    // NO KEY UPDATE remains compatible with receipt FKs.
    internal override Task<CreationAddress?> LockRootAddressAsync(KernelDb db, string tenant, string reference, CancellationToken token) =>
        db.Database.SqlQuery<CreationAddress>($"""
            SELECT "Actor" AS "Id", "Creation" FROM "FoundationRootBirths"
            WHERE "Tenant" = {tenant} AND "Reference" = {reference} FOR NO KEY UPDATE
            """).SingleOrDefaultAsync(token);

    internal override Task<string?> ReadOperatorReceiptAsync(KernelDb db, string tenant, string digest, bool liveOnly,
        CancellationToken token) => liveOnly
        ? db.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM "FoundationOperatorReceipts"
            WHERE "Tenant" = {tenant} AND "Operation" = {digest} AND "Until" >= floor(extract(epoch from clock_timestamp()) * 1000)::bigint
            """).SingleOrDefaultAsync(token)
        : db.Database.SqlQuery<string>($"""
            SELECT "Reference" AS "Value" FROM "FoundationOperatorReceipts" WHERE "Tenant" = {tenant} AND "Operation" = {digest}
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
        long windowMs, CancellationToken token)
    {
        var receipt = await db.Database.SqlQuery<long>($"""
            INSERT INTO "FoundationOperatorReceipts" AS r ("Tenant","Operation","Reference","Until")
            SELECT {tenant},{digest},{reference},floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {windowMs}
            ON CONFLICT ("Tenant","Operation") DO UPDATE SET "Reference" = EXCLUDED."Reference",
                "Until" = floor(extract(epoch from clock_timestamp()) * 1000)::bigint + {windowMs}
            WHERE r."Until" < floor(extract(epoch from clock_timestamp()) * 1000)::bigint RETURNING "Until" AS "Value"
            """).ToListAsync(token);
        return receipt.Count == 0 ? null : receipt.Single();
    }

    internal override Task<int> EnqueueOperatorAsync(KernelDb db, OperatorRow row, CancellationToken token) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("InboxScope", "Id", "Partition", "Target", "Kind", "Start", "Due", "KeepUntil", "Done", "Seen", "Attempts", "Trial", "ReplyTo")
            SELECT {InboxKey.FoundationOccurrenceScope}, {row.Id}, {row.Partition}, {row.Target}, {row.Kind}, {row.Header}, {row.Due}, {row.KeepUntil}, false, 0, 0, 0, {row.ReplyTo}
            """, token);

    // The checkpoint stays shared-locked until the receipt and occurrence commit, so its status and marks cannot move underneath them.
    internal override Task<OperatorTargetRow?> LockOperatorTargetAsync(KernelDb db, CreationAddress address, string tenant, string reference,
        bool withHeader, CancellationToken token) =>
        db.Database.SqlQuery<OperatorTargetRow>($"""
            SELECT i."Status", i."Suspended", i."FoundationTerminalRevision" AS "TerminalRevision", i."FoundationTerminalAt" AS "TerminalAt",
                i."FoundationParkRevision" AS "ParkRevision", i."FoundationParkAt" AS "ParkAt",
                i."FoundationParkClearing" IS NOT NULL AS "Clearing", CASE WHEN {withHeader} THEN i."FoundationHeader" END AS "Header"
            FROM "Instances" i
            WHERE i."Id" = {address.Id} AND i."FoundationTenant" = {tenant} AND i."FoundationReference" = {reference} AND NOT i."Retired"
            FOR SHARE OF i
            """).SingleOrDefaultAsync(token);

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
}
