using System.Security.Cryptography;
using Kernel.Durable;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    internal static async Task<FoundationReadCursor> ReadSelectionCursorAsync(KernelDb db, CancellationToken token) =>
        new(HMACSHA256.HashData(await ReadRootIssuerKeyAsync(db, token), "elsa-preview/journal-cursor/1"u8));

    /// <summary>Admits an operator command, or returns null when its caller stopped waiting first.</summary>
    internal Task<Contract.Admission?> OperateAsync(OperatorCommandRequest command, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null) =>
        new OperatorAdmission(new OperatorStore(this), deduplicationWindow, pressure).AdmitAsync(command, token, reserved);

    // SQLite has one writer. An attempt that writes holds the store from its first read, so nothing here locks. A busy node only reads.
    private sealed class OperatorStore(SqliteRootAdmission admission) : IOperatorStore
    {
        public Task<T> RunAsync<T>(Func<IOperatorTransaction, CancellationToken, Task<T>> work, bool readOnly,
            CancellationToken token) =>
            admission.InAdmissionTransactionAsync(async (db, ct) =>
                await work(new OperatorTransaction(db, await SqliteRootAdmission.ReadClockAsync(db, ct)), ct), token, readOnly: readOnly);
    }

    private sealed class OperatorTransaction(KernelDb db, long now) : IOperatorTransaction
    {
        public Task<long> ReadClockAsync(CancellationToken token) => Task.FromResult(now);

        public Task<FoundationReadCursor> ReadSelectionCursorAsync(CancellationToken token) =>
            SqliteRootAdmission.ReadSelectionCursorAsync(db, token);

        public async Task<IRetentionDecision> ReadRetentionAsync(string tenant, CancellationToken token) =>
            await EfStore.ReadRetentionAdmissionPolicyAsync(db, tenant, now, token);

        public Task<CreationAddress?> FindRootAsync(string tenant, string reference, bool exclusive, CancellationToken token) =>
            db.Database.SqlQuery<CreationAddress>($"""
                SELECT "Actor" AS "Id", "Creation" FROM "FoundationRootBirths"
                WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Creation" = 1
                """).SingleOrDefaultAsync(token);

        public async Task<OperatorTarget?> LockTargetAsync(CreationAddress root, string tenant, string reference, bool withHeader,
            CancellationToken token) =>
            (await db.Database.SqlQuery<OperatorTargetRow>($"""
                SELECT "Status", "Suspended", "FoundationTerminalRevision" AS "TerminalRevision", "FoundationTerminalAt" AS "TerminalAt",
                    "FoundationParkRevision" AS "ParkRevision", "FoundationParkAt" AS "ParkAt",
                    "FoundationParkClearing" IS NOT NULL AS "Clearing", CASE WHEN {withHeader} THEN "FoundationHeader" END AS "Header"
                FROM "Instances"
                WHERE "Id" = {root.Id} AND "Partition" = {new InstanceRef(root.Id).Partition}
                    AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference} AND NOT "Retired"
                """).SingleOrDefaultAsync(token))?.Read();

        public Task<bool> LockPendingCreatorAsync(string reference, CancellationToken token) =>
            db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "FoundationRootBirths" b
                    JOIN "Messages" m ON m."Id" = b."Creator" AND m."InboxScope" = 0 AND m."Target" = b."Actor" AND m."Partition" = b."Partition"
                    WHERE b."Reference" = {reference} AND NOT m."Done") AS "Value"
                """).SingleAsync(token);

        public Task<string?> ReadReceiptAsync(string tenant, string digest, bool liveOnly, CancellationToken token) =>
            db.Database.SqlQuery<string>($"""
                SELECT "Reference" AS "Value" FROM "FoundationOperatorReceipts"
                WHERE "Tenant" = {tenant} AND "Operation" = {digest} AND (NOT {liveOnly} OR "Until" >= {now})
                """).SingleOrDefaultAsync(token);

        public async Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token) =>
            (await EfStore.ReadFailedParkDeliveryAsync(db, tenant, reference, park, token))?.Proof;

        public Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token) =>
            EfStore.SqliteHeldOperatorCapacityReachedAsync(db, root.Id, new InstanceRef(root.Id).Partition, limit, token);

        public async Task<long?> TryWriteReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token)
        {
            var until = checked(now + windowMs);
            return await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationOperatorReceipts" ("Tenant", "Operation", "Reference", "Until")
                VALUES ({tenant}, {digest}, {reference}, {until})
                ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = excluded."Reference", "Until" = excluded."Until"
                WHERE "Until" < {now}
                """, token) == 1 ? until : null;
        }

        public Task EnqueueAsync(OperatorRow row, CancellationToken token) =>
            SqliteRootAdmission.EnqueueAsync(db, row.Target, row.Partition, row.Id, InboxKey.FoundationOccurrenceScope, row.Kind, row.Header,
                payload: null, row.Due, row.KeepUntil, row.ReplyTo, token);
    }

    internal async ValueTask<Contract.ActorStatus?> ReadOperatorStatusAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        await db.Database.OpenConnectionAsync(token);
        await EfStore.RequireSqliteRootAdmissionAsync(db, token);
        var result = await db.Database.SqlQuery<int?>($"""
            SELECT i."Status" AS "Value" FROM "Instances" i
                JOIN "FoundationRootBirths" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                    AND b."Reference" = i."FoundationReference" AND b."Tenant" = i."FoundationTenant"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1
            """).SingleOrDefaultAsync(token);
        return (Contract.ActorStatus?)result;
    }
}
