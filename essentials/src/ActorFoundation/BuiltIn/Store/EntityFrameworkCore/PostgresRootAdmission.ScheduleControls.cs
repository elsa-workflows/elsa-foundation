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
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
        await RootScheduleOwnerMode.RequireAsync(db, actorType, token);
        // The first Stop has no inventory or watermark row to lock. Serialize both first writers and later updates.
        var lockIdentity = DurableKeyJson.Write(new[] { "schedule-control", tenant, intent.Key.Key });
        await RootAdmissionStatements.For(db).LockScheduleControlAsync(db, lockIdentity, token);

        var reference = await RootScheduleInventory.FindAsync(db, tenant, intent.Key, actorType, token);
        var current = await RootScheduleControls.ReadAsync(db, tenant, intent.Key, token);
        if (RootScheduleControls.Settle(current, tenant, actorType, intent, reference) is { } prior)
        {
            await transaction.CommitAsync(token);
            return prior;
        }

        if (reference is null && intent.Kind == Contract.ScheduleControlKind.Set)
        {
            var specification = RootScheduleInventory.CreatorSpecification(intent.Key, actorType, intent.SetHeader!);
            var creator = await RootAdmissionStatements.For(db).WriteScheduleCreatorAsync(db, tenant, intent.Key, actorType, specification, issuer,
                token);
            if (creator.Write is not { Claimed: true, Enqueued: true })
                throw new StoreFormatException("The schedule control could not create its exact schedule root.");
            reference = creator.Reference;
        }
        else if (reference is not null)
        {
            var envelope = intent.Encode(tenant, actorType, reference);
            if (await RootAdmissionStatements.For(db).EnqueueScheduleControlAsync(db, tenant, intent, actorType, reference, envelope, token) != 1)
                throw new StoreFormatException("The schedule control could not enqueue to its exact schedule root.");
        }

        await RootScheduleControls.WriteAsync(db, tenant, actorType, intent, reference, current, token);
        await transaction.CommitAsync(token);
        return new(Contract.ScheduleControlOutcome.Applied, reference is null ? null : new Contract.ActorRef(reference));
    }
}
