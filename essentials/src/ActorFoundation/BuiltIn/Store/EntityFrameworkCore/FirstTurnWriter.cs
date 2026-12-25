using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Saves the first turn of a workflow in the open transaction of its <see cref="KernelDb"/>: it settles the message that started the
/// workflow, and adds the workflow and its row in the list. The commit has already written the turn's journal, new messages and waits.
/// </summary>
internal static class FirstTurnWriter
{
    /// <summary>False when the start is no longer what the turn ran on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, FirstRootCheckpoint first, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        if (await ReadStartAsync(db, engine, first, token) is not { } start ||
            !first.MatchesCreator(PostgresRootAdmission.DecodeCreator(RootTurnWriter.ToKernel(start), children: true))) return false;
        // A failed start stays, so that a recovery can run it again.
        if (first.Parks) (start.Done, start.Trial, start.KeptBy) = (true, 0, (short)ParkKeepReason.Consumed);
        else engine.Remove(start);
        AddWorkflow(db, engine, first, db.FencedAt);
        try { await engine.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return false; }
        return first.ChildEffects is null || await first.ChildEffects.BindAsync(db, first.Tenant, token);
    }

    private static Task<StoredMessage?> ReadStartAsync(KernelDb db, ActorFoundationDbContext engine, FirstRootCheckpoint first, CancellationToken token)
    {
        var creator = first.Creator;
        var fingerprint = CreationProtocol.Fingerprint(creator.Start, creator.Kind, creator.Payload);
        var births = engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == first.Tenant && birth.Reference == first.Reference &&
            birth.Creation == 1 && birth.Fingerprint == fingerprint);
        return engine.Set<StoredMessage>()
            .Where(row => row.Id == creator.InboxKey.Id && row.InboxScope == 0 && row.Target == creator.Target.Id && !row.Done &&
                row.KeepUntil == null && row.EventMatch == null && row.KeptBy == null && row.Due <= db.FencedAt &&
                births.Any(birth => birth.Creator == row.Id && birth.Actor == row.Target && birth.Partition == row.Partition))
            .SingleOrDefaultAsync(token);
    }

    /// <summary>Adds the workflow and its row in the list, as they are after the first turn at <paramref name="now"/>.</summary>
    internal static void AddWorkflow(KernelDb db, ActorFoundationDbContext engine, FirstRootCheckpoint first, long now)
    {
        var row = first.Row;
        var listed = EngineDialect.For(db).ReadListHeader(first.Header);
        var ended = !first.Parks && RootState.Ends(row.Status);
        var (endedAt, terminalRevision) = ended ? (now, row.Revision) : ((long?)null, (long?)null);
        var (parkAt, parkRevision) = first.Parks ? (now, row.Revision) : ((long?)null, (long?)null);
        engine.Add(new StoredActor
        {
            Id = row.Id, Partition = first.Creator.Target.Partition, Tenant = first.Tenant, Reference = first.Reference,
            Status = (int)row.Status, State = RootState.Prefix + StoredState.Encode(row), StateWire = first.Wire, StateVersion = row.StateVersion,
            Header = first.Header, Revision = row.Revision, WriteRevision = row.Revision, History = (int)row.History, Jobs = row.Jobs,
            NextJobGeneration = row.NextJobGeneration, Parent = row.Parent, Children = row.Children, Fault = row.Fault,
            TerminalAt = endedAt, TerminalRevision = terminalRevision, ParkAt = parkAt, ParkRevision = parkRevision
        });
        engine.Add(new ActorListItemEntity
        {
            Tenant = first.Tenant, Reference = first.Reference, Status = (int)row.Status, Type = listed.Type, Labels = listed.Labels,
            DefinitionKey = listed.DefinitionKey, CorrelationKey = listed.CorrelationKey, SortAt = now,
            EndedAt = endedAt, TerminalRevision = terminalRevision, ParkAt = parkAt, ParkRevision = parkRevision,
            ParkFault = first.Parks ? row.Fault : null
        });
    }
}
