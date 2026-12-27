using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Saves the first turn of a workflow in the open transaction of its <see cref="EngineDb"/>: it settles the message that started the
/// workflow, and adds the workflow and its row in the list. The commit has already written the turn's journal, new messages and waits.
/// </summary>
internal static class FirstTurnWriter
{
    /// <summary>False when the start is no longer what the turn ran on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(EngineDb db, FirstRootCheckpoint first, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        if (await ReadStartAsync(db, engine, first, token) is not { } start ||
            !first.MatchesCreator(CreatorRows.Decode(WorkflowInbox.ToEngine(start)))) return false;
        // A failed start stays, so that a recovery can run it again.
        if (first.Parks) WorkflowInbox.Keep(start, ParkKeepReason.Consumed);
        else engine.Remove(start);
        AddWorkflow(db, engine, first);
        try { await engine.SaveChangesAsync(token); }
        catch (DbUpdateConcurrencyException) { return false; }
        return await ChildWriter.TrySaveAsync(db, engine, first.Tenant, first.ChildEffects, token);
    }

    private static Task<StoredMessage?> ReadStartAsync(EngineDb db, EngineDbContext engine, FirstRootCheckpoint first, CancellationToken token)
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

    /// <summary>Adds the workflow and its row in the list, as they are after the first turn.</summary>
    internal static void AddWorkflow(EngineDb db, EngineDbContext engine, FirstRootCheckpoint first)
    {
        var row = first.Row;
        var ended = !first.Parks && RootState.Ends(row.Status);
        var stored = new StoredActor
        {
            Id = row.Id, Partition = first.Creator.Target.Partition, Tenant = first.Tenant, Reference = first.Reference,
            Status = (int)row.Status, State = RootState.Prefix + StoredState.Encode(row), StateWire = first.Wire, StateVersion = row.StateVersion,
            Header = first.Header, Revision = row.Revision, WriteRevision = row.Revision, History = (int)row.History, Jobs = row.Jobs,
            NextJobGeneration = row.NextJobGeneration, Parent = row.Parent, Children = row.Children, Fault = row.Fault
        };
        if (ended) (stored.TerminalAt, stored.TerminalRevision) = (db.FencedAt, row.Revision);
        if (first.Parks) (stored.ParkAt, stored.ParkRevision) = (db.FencedAt, row.Revision);
        engine.Add(stored);
        StageRecordedValues(engine, first.Contributions, first.Tenant, first.Reference, first.JournalRevision, db.FencedAt);
        engine.Add(HeldWorkflow.ListItem(EngineDialect.For(db), stored, listedAt: db.FencedAt));
    }
}
