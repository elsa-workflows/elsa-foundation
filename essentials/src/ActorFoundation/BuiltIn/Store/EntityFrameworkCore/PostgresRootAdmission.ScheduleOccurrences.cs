using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal static async Task VerifyScheduleOccurrenceStoreAsync(KernelDb db, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
    }

    internal async Task<bool> IsScheduledOccurrenceRetiredAsync(string tenant, RootScheduleOccurrence occurrence, StartSpec pinnedWorkflow,
        string actorReference, CancellationToken token)
    {
        occurrence.Validate();
        FoundationRootCreator.RequireCreator(occurrence.CreatorOperation, pinnedWorkflow);
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
        if (await RootScheduleInventory.FindAsync(db, tenant, occurrence.Schedule,
                RootScheduleInventory.RequireActorType(scheduleActorType), token)
            != occurrence.ScheduleReference)
            return false;
        var birth = ScheduledWorkflowBirth.Create(tenant, occurrence, pinnedWorkflow, issuer.Key, issuer.Partitions);
        if (birth.Reference != actorReference) return false;
        return await birth.IsRetiredAsync(db, tenant, token);
    }

    internal async Task<Contract.Admission> AdmitScheduledOccurrenceAsync(string tenant, RootScheduleOccurrence occurrence,
        StartSpec pinnedWorkflow, CancellationToken token)
    {
        occurrence.Validate();
        FoundationRootCreator.RequireCreator(occurrence.CreatorOperation, pinnedWorkflow);
        var actorType = RootScheduleInventory.RequireActorType(scheduleActorType);
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
        await RootScheduleOwnerMode.RequireAsync(db, actorType, token);
        if (await RootScheduleInventory.FindAsync(db, tenant, occurrence.Schedule, actorType, token) != occurrence.ScheduleReference)
            return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch);

        var birth = ScheduledWorkflowBirth.Create(tenant, occurrence, pinnedWorkflow, issuer.Key, issuer.Partitions);
        if (await birth.ReadReceiptAsync(db, tenant, token))
            return await CompleteAsync(Contract.AdmissionOutcome.Duplicate);

        var creator = birth.Creator;
        try { attempt?.Require(creator.Target.Partition); }
        catch (RootAdmissionRefused)
        {
            if (!await birth.ReadReceiptAsync(db, tenant, token)) throw;
            return await CompleteAsync(Contract.AdmissionOutcome.Duplicate);
        }
        var (header, payload) = EncodeCreator(creator);
        if (!FitsEnvelope(header, payload)) throw new MetadataLimitExceeded(nameof(pinnedWorkflow), EfStore.RootContentBytes);
        var result = await RootAdmissionStatements.For(db).WriteScheduledBirthAsync(db, tenant, birth, header, payload, token);
        if (result.Claimed)
        {
            if (!result.Enqueued) throw new StoreFormatException("The scheduled workflow birth has an incomplete creator or lineage receipt.");
            db.InboxWrites.Add(creator.Target.Partition);
            return await CompleteAsync(Contract.AdmissionOutcome.Accepted);
        }
        if (!await birth.ReadReceiptAsync(db, tenant, token))
            throw new StoreFormatException("A concurrent scheduled start has no committed birth.");
        return await CompleteAsync(Contract.AdmissionOutcome.Duplicate);

        async Task<Contract.Admission> CompleteAsync(Contract.AdmissionOutcome outcome)
        {
            await CommitAsync(db, transaction, token);
            if (outcome == Contract.AdmissionOutcome.Accepted) attempt?.Committed();
            return new(outcome, new Contract.ActorRef(birth.Reference));
        }
    }
}
