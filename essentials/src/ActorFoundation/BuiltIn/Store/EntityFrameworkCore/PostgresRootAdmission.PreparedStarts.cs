using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;
using static Kernel.EntityFramework.PostgresRootAdmissionStatements;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    private sealed record PreparedStartPlan(PreparedRootStart Stage, PendingRootStart Offer, Message Creator, string Header, string? Payload);

    internal async Task<Contract.Admission?> AdmitProtectedRootStartAsync(string tenant, string operation, StartSpec spec,
        ProtectRootStartAsync protectRootStart, CancellationToken token, CancellationToken caller)
    {
        var receipt = await AdmitProtectedRootAsync(tenant, operation, spec, null, null, protectRootStart, token, caller);
        return receipt is null ? null : new(receipt.Duplicate ? Contract.AdmissionOutcome.Duplicate : Contract.AdmissionOutcome.Accepted,
            new Contract.ActorRef(receipt.Reference));
    }

    private async Task<Receipt?> AdmitProtectedRootAsync(string tenant, string operation, StartSpec spec,
        TimeSpan? keepFor, DirectReply? reply, ProtectRootStartAsync protectRootStart, CancellationToken token, CancellationToken commitToken,
        string? eventTarget = null)
    {
        FoundationRootCreator.RequireCreator(operation, spec);
        var windowMs = (long)ReceiptWindow(deduplicationWindow, keepFor).TotalMilliseconds;
        var storedOperation = eventTarget is not null ? RootEventStarts.Operation(eventTarget) :
            reply is null ? ProtectedStartRules.OneWayOperation(operation) : operation;
        var digest = FoundationRootCreator.OperationDigest(storedOperation);
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        var (duplicate, plan) = await PrepareAsync();
        if (plan is null) return duplicate;

        // PrepareAsync has committed and disposed its connection and locks. The host may use another database.
        var protectedStart = await RootPreparedStarts.ProtectAsync(protectRootStart, plan.Offer, token);

        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        var stage = plan.Stage;
        if (eventTarget is not null)
        {
            if (await RootEventStarts.CheckTargetAsync(db, tenant, eventTarget, spec, lockRow: true, token) is { } settled)
            {
                await PreparedStartStatements.For(db).ConsumeAsync(db, stage, token);
                await transaction.CommitAsync(token);
                return new(settled, true);
            }
        }
        if (!protectedStart)
        {
            await PreparedStartStatements.For(db).ConsumeAsync(db, stage, token);
            var winner = eventTarget is null ? await RootAdmissionStatements.For(db).ReadStartReceiptAsync(db, tenant, digest, liveOnly: true, token) : null;
            var open = await RootAdmissionStatements.For(db).IsBeforeDeadlineAsync(db, stage.Deadline, token);
            await transaction.CommitAsync(token);
            if (!open) return null;
            if (winner is not null) return new(winner, true);
            throw new RootAdmissionRefused(Contract.RefusalReason.TargetMismatch, TimeSpan.Zero);
        }

        if (!await RootAdmissionStatements.For(db).IsBeforeDeadlineAsync(db, stage.Deadline, token)) return null;
        if (!await PreparedStartStatements.For(db).ConsumeAsync(db, stage, token))
        {
            var winner = eventTarget is null ? await RootAdmissionStatements.For(db).ReadStartReceiptAsync(db, tenant, digest, liveOnly: true, token) : null;
            return winner is null ? null : new(winner, true);
        }

        // The preparation stays consumed only if the original receipt, birth, and creator transaction commits.
        var write = await RootAdmissionStatements.For(db).WriteStartAsync(db, new(tenant, digest, stage.Reference, windowMs,
            plan.Creator, stage.Fingerprint, plan.Header, plan.Payload, reply?.Address), token);
        if (!await RootAdmissionStatements.For(db).IsBeforeDeadlineAsync(db, stage.Deadline, token)) return null;
        if (!write.Claimed)
        {
            if (eventTarget is not null) throw new StoreFormatException("An event start receipt has no settled target.");
            var winner = await RootAdmissionStatements.For(db).ReadStartReceiptAsync(db, tenant, digest, liveOnly: false, token)
                ?? throw new InvalidOperationException("The conflicting root receipt no longer exists.");
            await transaction.CommitAsync(token);
            return new(winner, true);
        }
        if (!write.Enqueued) throw new InvalidOperationException("A protected root start must commit its creator with the receipt.");
        if (eventTarget is not null) await RootEventStarts.SettleAsync(db, tenant, eventTarget, spec, stage, token);
        if (eventTarget is not null && !await RootAdmissionStatements.For(db).IsBeforeDeadlineAsync(db, stage.Deadline, token)) return null;
        // Once COMMIT starts, local one-way expiry cannot turn a landed birth into a NodeBusy refusal.
        token.ThrowIfCancellationRequested();
        db.InboxWrites.Add(plan.Creator.Target.Partition);
        await CommitAsync(db, transaction, commitToken);
        attempt?.Committed();
        return new(stage.Reference, false);

        async Task<(Receipt? Duplicate, PreparedStartPlan? Plan)> PrepareAsync()
        {
            await using var preparation = create();
            await using var transaction = await preparation.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            var issuer = await RootAdmissionStatements.For(preparation).LockFormatAndReadIssuerAsync(preparation, token);
            async Task<string?> ReadExistingAsync() => eventTarget is null
                ? await RootAdmissionStatements.For(preparation).ReadStartReceiptAsync(preparation, tenant, digest, liveOnly: true, token)
                : await RootEventStarts.CheckTargetAsync(preparation, tenant, eventTarget, spec, lockRow: false, token);
            if (reply is not null && !await RootAdmissionStatements.For(preparation).IsBeforeDeadlineAsync(preparation, reply.Deadline, token)) return (null, null);
            var existing = await ReadExistingAsync();
            if (existing is not null) return (new(existing, true), null);

            var name = tenant + "_" + Guid.NewGuid().ToString("N");
            var preferred = InstanceRef.Spread(name, issuer.PartitionCount);
            var actor = InstanceRef.In(attempt?.Place(preferred, issuer.PartitionCount) ?? preferred, name);
            try { attempt?.Require(actor.Partition); }
            catch (RootAdmissionRefused)
            {
                // A concurrent ingress may have committed while the attempted placement was refused.
                existing = await ReadExistingAsync();
                if (existing is null) throw;
                return (new(existing, true), null);
            }

            var reference = FoundationRootCreator.ReferenceFor(issuer.Key, tenant, new(actor.Id, 1));
            var creator = FoundationRootCreator.Create(actor, storedOperation, digest, spec, null, reply?.Address);
            var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload)!;
            var (header, payload) = EncodeCreator(creator);
            if (!FitsEnvelope(header, payload, reply?.Address))
            {
                existing = await ReadExistingAsync();
                if (existing is not null) return (new(existing, true), null);
                throw new MetadataLimitExceeded(nameof(spec), EfStore.RootContentBytes);
            }

            var now = await RootAdmissionStatements.For(preparation).ReadClockAsync(preparation, token);
            var deadline = reply?.Deadline ?? RootPreparedStarts.OneWayDeadline(now);
            if (deadline <= now) return (null, null);
            var stage = new PreparedRootStart(tenant, reference, actor.Id, actor.Partition, digest, fingerprint, deadline);
            var offer = RootPreparedStarts.Offer(stage, spec, issuer.Key);
            if (!await PreparedStartStatements.For(preparation).RecordAsync(preparation, stage, StartLabels.Executable(spec), token))
                return (null, null);
            await transaction.CommitAsync(token);
            return (null, new(stage, offer, creator, header, payload));
        }
    }
}
