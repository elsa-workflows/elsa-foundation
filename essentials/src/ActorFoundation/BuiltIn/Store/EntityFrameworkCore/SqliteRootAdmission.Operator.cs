using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    internal static async Task<FoundationReadCursor> ReadSelectionCursorAsync(KernelDb db, CancellationToken token) =>
        new(HMACSHA256.HashData(await ReadRootIssuerKeyAsync(db, token), "elsa-preview/journal-cursor/1"u8));

    internal Task<Contract.Admission> RetentionDeleteAsync(string tenant, Contract.ActorRef reference, string selection, CancellationToken token) =>
        OperateAsync(tenant, reference, "", Kinds.Delete, selection, null, null, token, retentionDelete: true);

    internal async Task<Contract.Admission> OperateAsync(string tenant, Contract.ActorRef reference, string operation, string kind,
        string selection, long? due, TimeSpan? keepFor, CancellationToken token, bool thenDelete = false, bool retentionDelete = false,
        HeldRootRequest? reply = null, RootAdmissionPressure.Attempt? reserved = null, bool retryFailedDelivery = false)
    {
        if (!FoundationRootCreator.IsGeneratedReference(reference.Id) || !retentionDelete && !FoundationMetadataLimits.IsOutsideMessageId(operation) ||
            kind is not (Kinds.Terminate or Kinds.Delete or Kinds.Recover) || thenDelete && kind != Kinds.Terminate || retentionDelete && kind != Kinds.Delete)
            return new(Contract.AdmissionOutcome.Refused);
        var window = ReceiptWindow(deduplicationWindow, keepFor);
        var deletion = kind == Kinds.Delete;
        var recover = kind == Kinds.Recover;
        if (recover && (due is not null || reply is not null))
            return new(Contract.AdmissionOutcome.Refused);
        var replyAddress = reply?.Address;
        if (reply is not null && (!reply.IsOpen || reply.Tenant != tenant || due is not null || retentionDelete ||
            !PostgresRootAdmission.ValidOperatorReply(replyAddress!, reply.Caller.Deadline)))
            return new(Contract.AdmissionOutcome.Refused);
        using var localAttempt = retentionDelete || reserved is not null ? null : pressure?.Begin(tenant, RootAdmissionPressure.Operator(kind));
        var attempt = reserved ?? localAttempt;
        return await WriteAsync<Contract.Admission>(async (db, now, ct) =>
        {
            if (recover && !db.UsesRootParkRecovery || retryFailedDelivery && (!recover || !db.UsesFailedDeliveryRecovery)) return new(Contract.AdmissionOutcome.Refused);
            var cursor = await ReadSelectionCursorAsync(db, ct);
            var terminal = deletion ? PostgresRootSelection.OpenTerminal(cursor, selection, tenant, reference.Id) : null;
            var park = terminal is null && !retentionDelete ? PostgresRootSelection.OpenPark(cursor, selection, tenant, reference.Id) : null;
            if (park is not { Revision: > 0, At: > 0 } && (recover || (deletion ? terminal is not { Revision: > 0 }
                : !PostgresRootSelection.MatchesRunning(cursor, selection, tenant, reference.Id))))
                return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.StaleSelection);
            var usesPolicy = retentionDelete && db.UsesRootRetentionPolicy;
            var target = await ReadTargetAsync(db, tenant, reference.Id, ct, includeRetentionHeader: usesPolicy);
            if (target is null)
                return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.StaleSelection);
            if (reply is not null && reply.Caller.Deadline <= now)
                throw new PostgresRootAdmission.OperatorReplyExpired();
            var policy = usesPolicy
                ? await EfStore.ReadRetentionAdmissionPolicyAsync(db, tenant, marker: null, now, ct) : null;
            var idKey = retentionDelete
                ? PostgresRootAdmission.RetentionOperationFor(tenant, reference.Id, 1, terminal!, policy?.Policy.Revision) : operation;
            var digest = PostgresRootAdmission.OperatorDigest(idKey, retryFailedDelivery ? park : null);
            var prior = await db.Database.SqlQuery<string>($"""
                SELECT "Reference" AS "Value" FROM "FoundationOperatorReceipts"
                WHERE "Tenant" = {tenant} AND "Operation" = {digest} AND "Until" >= {now}
                """).SingleOrDefaultAsync(ct);
            if (prior == reference.Id) return new(Contract.AdmissionOutcome.Duplicate, reference);
            var eligible = park is not null ? await MatchesParkAsync(db, tenant, reference.Id, target, park, ct)
                : terminal is not null ? target.Terminal && await MatchesTerminalAsync(db, tenant, reference.Id, target, terminal, ct)
                : target.Status == (int)InstanceStatus.Running ||
                    thenDelete && target.Terminal && await MatchesTerminalAsync(db, tenant, reference.Id, target, null, ct);
            var failed = retryFailedDelivery && eligible && prior is null
                ? await EfStore.ReadFailedParkDeliveryAsync(db, tenant, reference.Id, park!, ct) : null;
            if (prior is not null || !eligible || retryFailedDelivery && failed is null || policy is not null && (target.Status is not { } status ||
                !policy.Allows(target.Header, (InstanceStatus)status, terminal!.At)))
                return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.StaleSelection);
            attempt?.RequireCapacity();
            if (reply is not null && await EfStore.SqliteHeldOperatorCapacityReachedAsync(db, target.Actor, target.Partition, ct))
                return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy);
            attempt?.Require(target.Partition);

            var until = checked(now + (long)window.TotalMilliseconds);
            RequireOne(await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "FoundationOperatorReceipts" ("Tenant", "Operation", "Reference", "Until")
                VALUES ({tenant}, {digest}, {reference.Id}, {until})
                ON CONFLICT ("Tenant", "Operation") DO UPDATE SET "Reference" = excluded."Reference", "Until" = excluded."Until"
                """, ct));
            var (id, header) = PostgresRootAdmission.EncodeOperator(reference.Id, idKey, digest, 1, kind, due,
                terminal, thenDelete: thenDelete, retentionDelete: retentionDelete, replyAddress: replyAddress,
                park: park, window: park is null ? null : (long)window.TotalMilliseconds, failedDeliveryProof: failed?.Proof);
            await EnqueueAsync(db, target.Actor, target.Partition, id, InboxKey.FoundationOccurrenceScope, kind,
                header, null, due, until, replyTo: replyAddress, token: ct);
            return new(Contract.AdmissionOutcome.Accepted, reference);
        }, token, attempt);
    }

    internal async ValueTask<Contract.ActorStatus?> ReadOperatorStatusAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        await db.Database.OpenConnectionAsync(token);
        await EfStore.RequireSqliteRootAdmissionAsync(db, definitions, token);
        var result = await db.Database.SqlQuery<int?>($"""
            SELECT i."Status" AS "Value" FROM "Instances" i
                JOIN "FoundationRootBirths" b ON b."Actor" = i."Id" AND b."Partition" = i."Partition"
                    AND b."Reference" = i."FoundationReference" AND b."Tenant" = i."FoundationTenant"
            WHERE b."Tenant" = {tenant} AND b."Reference" = {reference} AND b."Creation" = 1
            """).SingleOrDefaultAsync(token);
        return (Contract.ActorStatus?)result;
    }

    internal async Task<Contract.Admission?> OperateHeldAsync(Contract.ActorRef reference, string kind, Contract.OperatorCommand command,
        HeldRootRequest request, CancellationToken token, RootAdmissionPressure.Attempt? reserved = null)
    {
        try
        {
            return await OperateAsync(request.Tenant, reference, request.Caller.Id, kind, command.Selection!, null, request.KeepFor,
                token, thenDelete: command.ThenDelete, reply: request, reserved: reserved);
        }
        catch (PostgresRootAdmission.OperatorReplyExpired) { return null; }
    }

    private static Task<bool> MatchesParkAsync(KernelDb db, string tenant, string reference, Target target, FoundationParkMark park,
        CancellationToken token) => db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances"
                WHERE "Id" = {target.Actor} AND "Partition" = {target.Partition} AND NOT "Retired"
                    AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference}
                    AND "Status" = {(int)InstanceStatus.Faulted} AND "FoundationParkAt" = {park.At}
                    AND "FoundationParkRevision" = {park.Revision} AND "FoundationParkClearing" IS NULL
                    AND "FoundationTerminalRevision" IS NULL AND "FoundationTerminalAt" IS NULL) AS "Value"
            """).SingleAsync(token);

    private static Task<bool> MatchesTerminalAsync(KernelDb db, string tenant, string reference, Target target, FoundationTerminalStamp? mark,
        CancellationToken token) => db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT 1 FROM "Instances"
                WHERE "Id" = {target.Actor} AND "Partition" = {target.Partition} AND NOT "Retired"
                    AND "FoundationTenant" = {tenant} AND "FoundationReference" = {reference}
                    AND "FoundationParkAt" IS NULL AND "FoundationTerminalRevision" IS NOT NULL AND "FoundationTerminalAt" IS NOT NULL
                    AND ({mark?.Revision} IS NULL OR
                        "FoundationTerminalRevision" = {mark?.Revision} AND "FoundationTerminalAt" = {mark?.At})) AS "Value"
            """).SingleAsync(token);
}
