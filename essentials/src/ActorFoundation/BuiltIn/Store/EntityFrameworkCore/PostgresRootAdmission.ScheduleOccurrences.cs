using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.EntityFramework.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal static async Task VerifyScheduleOccurrenceStoreAsync(KernelDb db, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        await PinScheduleSourceAsync(db, writing: false, token, loadIssuer: true);
    }

    internal async Task<bool> IsScheduledOccurrenceRetiredAsync(string tenant, RootScheduleOccurrence occurrence, StartSpec pinnedWorkflow,
        string actorReference, CancellationToken token, bool requireLineage = false)
    {
        occurrence.Validate();
        FoundationRootCreator.RequireCreator(occurrence.CreatorOperation, pinnedWorkflow);
        await using var db = create();
        if (!db.UsesRootScheduleSettlement) throw new NotSupportedException("The profile does not confirm scheduled workflow retirement.");
        if (requireLineage && !db.UsesRootScheduleLineage) return false;
        // Read the catalog after taking the lineage DDL lock. The final statement observes the birth, tombstone and
        // cohort in one snapshot, so it does not use a snapshot opened before a concurrent DDL transaction finished.
        await using var transaction = await db.Database.BeginTransactionAsync(db.UsesRootScheduleLineage
            ? System.Data.IsolationLevel.ReadCommitted : System.Data.IsolationLevel.RepeatableRead, token);
        var pin = await PinScheduleSourceAsync(db, writing: false, token, loadIssuer: true);
        if (requireLineage && await RootScheduleInventory.FindAsync(db, tenant, occurrence.Schedule,
                RootScheduleInventory.RequireActorType(scheduleActorType), token, query => RootAdmissionStatements.For(db).BindOccurrenceRootSource(query, pin, lineage: true))
            != occurrence.ScheduleReference)
            return false;
        var issuer = pin.Issuer ?? throw new StoreFormatException("The pinned root store has no issuer.");
        var birth = ScheduledWorkflowBirth.Create(tenant, occurrence, pinnedWorkflow, issuer.Key, issuer.Partitions);
        if (birth.Reference != actorReference) return false;
        return await birth.IsRetiredAsync(db, tenant, token, query => RootAdmissionStatements.For(db).BindOccurrenceRootSource(query, pin, db.UsesRootScheduleLineage,
            retirement: true));
    }

    internal async Task<Contract.Admission> AdmitScheduledOccurrenceAsync(string tenant, RootScheduleOccurrence occurrence,
        StartSpec pinnedWorkflow, CancellationToken token)
    {
        occurrence.Validate();
        FoundationRootCreator.RequireCreator(occurrence.CreatorOperation, pinnedWorkflow);
        var actorType = RootScheduleInventory.RequireActorType(scheduleActorType);
        using var attempt = pressure?.Begin(tenant, RootAdmissionKind.Start);
        await using var db = create();
        if (!db.UsesRootScheduleSettlement) throw new NotSupportedException("The profile does not admit scheduled workflow occurrences.");
        RequirePressureProfile(db);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        var pin = await PinScheduleSourceAsync(db, writing: true, token);
        await RequireScheduleOwnerAsync(db, pin, actorType, token);
        if (await RootScheduleInventory.FindAsync(db, tenant, occurrence.Schedule, actorType, token, Bind) != occurrence.ScheduleReference)
            return new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.TargetMismatch);

        var issuer = pin.Issuer ?? throw new StoreFormatException("The pinned root store has no issuer.");
        var birth = ScheduledWorkflowBirth.Create(tenant, occurrence, pinnedWorkflow, issuer.Key, issuer.Partitions);
        if (await birth.ReadReceiptAsync(db, tenant, token, Bind))
            return await CompleteAsync(Contract.AdmissionOutcome.Duplicate);

        var creator = birth.Creator;
        try { attempt?.Require(creator.Target.Partition); }
        catch (RootAdmissionRefused)
        {
            if (!await birth.ReadReceiptAsync(db, tenant, token, Bind)) throw;
            return await CompleteAsync(Contract.AdmissionOutcome.Duplicate);
        }
        var (header, payload) = EncodeCreator(creator);
        if (!FitsEnvelope(header, payload)) throw new MetadataLimitExceeded(nameof(pinnedWorkflow), EfStore.RootContentBytes);
        var result = await RootAdmissionStatements.For(db).WriteScheduledBirthAsync(db, tenant, birth, header, payload, Bind, token);
        if (!result.SourceReady) throw new StoreFormatException("The pinned schedule store changed during occurrence admission.");
        if (result.Claimed)
        {
            if (!result.Enqueued) throw new StoreFormatException("The scheduled workflow birth has an incomplete creator or lineage receipt.");
            db.InboxWrites.Add(creator.Target.Partition);
            return await CompleteAsync(Contract.AdmissionOutcome.Accepted);
        }
        if (!await birth.ReadReceiptAsync(db, tenant, token, Bind))
            throw new StoreFormatException("A concurrent scheduled start has no committed birth.");
        return await CompleteAsync(Contract.AdmissionOutcome.Duplicate);

        FormattableString Bind(FormattableString query) =>
            RootAdmissionStatements.For(db).BindOccurrenceRootSource(query, pin, db.UsesRootScheduleLineage);

        async Task<Contract.Admission> CompleteAsync(Contract.AdmissionOutcome outcome)
        {
            await CommitAsync(db, transaction, token);
            if (outcome == Contract.AdmissionOutcome.Accepted) attempt?.Committed();
            return new(outcome, new Contract.ActorRef(birth.Reference));
        }
    }
}
