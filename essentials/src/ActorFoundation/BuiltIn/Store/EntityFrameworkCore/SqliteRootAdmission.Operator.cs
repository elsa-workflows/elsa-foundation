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

    private sealed class OperatorStore(SqliteRootAdmission admission) : IOperatorStore
    {
        public Task<T> RunAsync<T>(Func<IOperatorTransaction, CancellationToken, Task<T>> work, bool readOnly,
            CancellationToken token) =>
            admission.InAdmissionTransactionAsync(async (db, ct) =>
                await work(new OperatorTransaction(db, await ReadClockAsync(db, ct)), ct), token, readOnly: readOnly);
    }

    private sealed class OperatorTransaction(KernelDb db, long now) : TargetTransaction(db, now), IOperatorTransaction
    {
        public Task<FoundationReadCursor> ReadSelectionCursorAsync(CancellationToken token) =>
            SqliteRootAdmission.ReadSelectionCursorAsync(Database, token);

        public async Task<IRetentionDecision> ReadRetentionAsync(string tenant, CancellationToken token) =>
            await EfStore.ReadRetentionAdmissionPolicyAsync(Database, tenant, Now, token);

        public Task<string?> ReadReceiptAsync(string tenant, string digest, bool liveOnly, CancellationToken token) =>
            Database.Database.SqlQuery<string>($"""
                SELECT "Reference" AS "Value" FROM "elsa_engine_operator_receipt"
                WHERE "Tenant" = {tenant} AND "Operation" = {digest} AND (NOT {liveOnly} OR "Until" >= {Now})
                """).SingleOrDefaultAsync(token);

        public async Task<string?> ReadFailedDeliveryAsync(string tenant, string reference, FoundationParkMark park, CancellationToken token) =>
            (await EfStore.ReadFailedParkDeliveryAsync(Database, tenant, reference, park, token))?.Proof;

        public Task<bool> HasHeldCallersAsync(CreationAddress root, int limit, CancellationToken token) =>
            EfStore.SqliteHeldOperatorCapacityReachedAsync(Database, root.Id, new InstanceRef(root.Id).Partition, limit, token);

        public async Task<long?> TryWriteReceiptAsync(string tenant, string digest, string reference, long windowMs, CancellationToken token)
        {
            var until = checked(Now + windowMs);
            return await Database.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "elsa_engine_operator_receipt" ("Tenant", "Operation", "Reference", "Until")
                VALUES ({tenant}, {digest}, {reference}, {until})
                ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = excluded."Reference", "Until" = excluded."Until"
                WHERE "Until" < {Now}
                """, token) == 1 ? until : null;
        }
    }

    internal async ValueTask<Contract.ActorStatus?> ReadOperatorStatusAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        await db.Database.OpenConnectionAsync(token);
        await EfStore.RequireSqliteRootAdmissionAsync(db, token);
        var result = await db.Database.SqlQuery<int?>($"""
            SELECT i."Status" AS "Value" FROM "elsa_engine_actor" i
                JOIN "elsa_engine_root" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                    AND b."Reference" = i."Reference" AND b."Tenant" = i."Tenant"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1
            """).SingleOrDefaultAsync(token);
        return (Contract.ActorStatus?)result;
    }
}
