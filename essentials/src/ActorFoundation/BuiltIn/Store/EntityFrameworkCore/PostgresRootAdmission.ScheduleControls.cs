using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal async Task<Contract.ScheduleControlResult> ApplyScheduleControlAsync(string tenant, ScheduleControlIntent intent, CancellationToken token)
    {
        intent.Validate();
        var actorType = RootScheduleInventory.RequireActorType(scheduleActorType);
        await using var db = create();
        if (!db.UsesRootScheduleControls) throw new NotSupportedException("The profile does not admit trusted schedule controls.");
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        var pin = await PinScheduleSourceAsync(db, writing: true, token);
        await RequireScheduleOwnerAsync(db, pin, actorType, token);
        try { await RootAdmissionStatements.For(db).LockScheduleControlSourcesAsync(db, token); }
        catch (Exception error) when (RootAdmissionStatements.For(db).IsUnavailableSource(error))
        {
            throw new StoreFormatException("The qualified schedule controls are unreadable.", error);
        }
        await RootAdmissionStatements.For(db).CheckScheduleControlsAsync(db, token);
        // The first Stop has no inventory or watermark row to lock. Serialize both first writers and later updates.
        var lockIdentity = DurableKeyJson.Write(new[] { "schedule-control", tenant, intent.Key.Key });
        await RootAdmissionStatements.For(db).LockScheduleControlAsync(db, lockIdentity, token);

        var reference = await RootScheduleInventory.FindAsync(db, tenant, intent.Key, actorType, token, Bind);
        var current = await RootScheduleControls.ReadAsync(db, tenant, intent.Key, token, Bind);
        if (current.Classify(tenant, actorType, intent, reference) is { } prior)
        {
            await transaction.CommitAsync(token);
            return prior;
        }

        if (reference is null && intent.Kind == Contract.ScheduleControlKind.Set)
        {
            var specification = RootScheduleInventory.CreatorSpecification(intent.Key, actorType, intent.SetHeader!);
            var creator = await RootAdmissionStatements.For(db).WriteScheduleCreatorAsync(db, tenant, intent.Key, actorType, specification, pin,
                Bind, token);
            if (creator.Write is not { SourceReady: true, Claimed: true, Enqueued: true })
                throw new StoreFormatException("The pinned schedule control could not create its exact schedule root.");
            reference = creator.Reference;
        }
        else if (reference is not null)
        {
            var envelope = intent.Encode(tenant, actorType, reference);
            if (await RootAdmissionStatements.For(db).EnqueueScheduleControlAsync(db, tenant, intent, actorType, reference, envelope, Bind,
                    token) != 1)
                throw new StoreFormatException("The pinned schedule control could not enqueue to its exact schedule root.");
        }

        await RootScheduleControls.WriteAsync(db, tenant, actorType, intent, reference, current, token, Bind);
        await transaction.CommitAsync(token);
        return new(Contract.ScheduleControlOutcome.Applied, reference is null ? null : new Contract.ActorRef(reference));

        FormattableString Bind(FormattableString sql) => RootAdmissionStatements.For(db).BindScheduleControlSource(sql, pin);
    }
}
