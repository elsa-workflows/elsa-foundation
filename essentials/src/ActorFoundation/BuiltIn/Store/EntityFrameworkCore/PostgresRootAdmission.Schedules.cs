using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal sealed record ScheduleWrite(bool SourceReady, bool Claimed, bool Enqueued);

    internal async Task<Contract.Admission> AdmitScheduleAsync(string tenant, ScheduleRootKey key, string typeData,
        CancellationToken cancellationToken)
    {
        key.Validate();
        var actorType = RootScheduleInventory.RequireActorType(scheduleActorType);
        var specification = RootScheduleInventory.CreatorSpecification(key, actorType, typeData);
        await using var db = create();
        if (!db.UsesRootScheduleInventory || db.UsesRootScheduleControls)
            throw new NotSupportedException("The profile does not admit unversioned schedule roots.");
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        var pin = await PinScheduleSourceAsync(db, writing: true, cancellationToken);
        if (await RootScheduleInventory.FindAsync(db, tenant, key, actorType, cancellationToken, Bind) is { } existing)
            return await CompleteAsync(existing, duplicate: true);

        var (result, reference) = await RootAdmissionStatements.For(db).WriteScheduleCreatorAsync(db, tenant, key, actorType, specification,
            pin, Bind, cancellationToken);
        if (!result.SourceReady) throw new StoreFormatException("The pinned schedule store changed during admission.");
        if (!result.Claimed)
        {
            // Read Committed observes the contender that resolved the unique key after the statement snapshot.
            var winner = await RootScheduleInventory.FindAsync(db, tenant, key, actorType, cancellationToken, Bind)
                ?? throw new StoreFormatException("A concurrent schedule claim has no admitted creator.");
            return await CompleteAsync(winner, duplicate: true);
        }
        if (!result.Enqueued) throw new StoreFormatException("The schedule claim has no creator.");
        return await CompleteAsync(reference, duplicate: false);

        FormattableString Bind(FormattableString sql) => RootAdmissionStatements.For(db).BindScheduleRootSource(sql, pin);

        async Task<Contract.Admission> CompleteAsync(string exactRef, bool duplicate)
        {
            await transaction.CommitAsync(cancellationToken);
            return new(duplicate ? Contract.AdmissionOutcome.Duplicate : Contract.AdmissionOutcome.Accepted, new Contract.ActorRef(exactRef));
        }
    }

    internal async Task<RootScheduleInventory.Page> ReadScheduleRootsAsync(string tenant, string definition, string? after, int limit,
        CancellationToken token)
    {
        var actorType = RootScheduleInventory.RequireActorType(scheduleActorType);
        await using var db = create();
        if (!db.UsesRootScheduleInventory) throw new NotSupportedException("The profile does not list schedule roots.");
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, token);
        var pin = await PinScheduleSourceAsync(db, writing: false, token);
        return await RootScheduleInventory.ListAsync(db, tenant, definition, actorType, after, limit, token,
            sql => RootAdmissionStatements.For(db).BindScheduleRootSource(sql, pin));
    }

    internal static async Task BindScheduleOwnerAsync(KernelDb db, string? auxiliaryActor, CancellationToken token)
    {
        if (!RootScheduleOwnerMode.Applies(db))
        {
            if (db.UsesRootScheduleControls && auxiliaryActor is null)
                throw new NotSupportedException("This PostgreSQL root profile requires a schedule owner.");
            return;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, token);
        var pin = await RootAdmissionStatements.For(db).PinAsync(db, loadIssuer: false, token)
            ?? throw new StoreFormatException("Binding the schedule owner mode requires a pinned root store.");
        await LockOwnerModeAsync(db, token);
        await RootScheduleOwnerMode.BindAsync(db, auxiliaryActor, token, sql => RootAdmissionStatements.For(db).BindOwnerModeSource(sql, pin));
        await transaction.CommitAsync(token);
    }

    private static async Task RequireScheduleOwnerAsync(KernelDb db, RootSource pin, string actorType, CancellationToken token)
    {
        if (!RootScheduleOwnerMode.Applies(db)) return;
        await LockOwnerModeAsync(db, token);
        await RootScheduleOwnerMode.RequireAsync(db, actorType, token, sql => RootAdmissionStatements.For(db).BindOwnerModeSource(sql, pin));
    }

    private static async Task<RootSource> PinScheduleSourceAsync(KernelDb db, bool writing, CancellationToken token, bool loadIssuer = false)
    {
        var statements = RootAdmissionStatements.For(db);
        RootSource pin;
        try
        {
            pin = await statements.PinScheduleSourceAsync(db, writing, token, loadIssuer);
        }
        catch (Exception error) when (statements.IsUnavailableSource(error))
        {
            throw new StoreFormatException("The qualified schedule inventory is unreadable.", error);
        }
        await RootScheduleInventory.RequirePostgresDefinitionsAsync(db, token);
        return pin;
    }

    private static async Task LockOwnerModeAsync(KernelDb db, CancellationToken token)
    {
        var statements = RootAdmissionStatements.For(db);
        try { await statements.LockOwnerModeSourcesAsync(db, token); }
        catch (Exception error) when (statements.IsUnavailableSource(error))
        {
            throw new StoreFormatException("The schedule owner mode is unreadable.", error);
        }
    }
}
