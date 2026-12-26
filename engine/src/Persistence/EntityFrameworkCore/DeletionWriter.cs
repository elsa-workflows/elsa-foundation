using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using static Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.EfStore;
using History = Elsa.Workflows.Engine.Durable.History;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Deletes a workflow that ended, that an operator ends with the same command, or that is parked, in the open transaction of <paramref name="db"/>.
/// Its row stays for a while without content, to answer late questions about it.
/// </summary>
internal sealed class DeletionWriter(KernelDb db, ActorFoundationDbContext engine, RootRetirement deletion)
{
    /// <summary>
    /// How long the row of a deleted run answers late questions, such as whether a start that nobody confirmed took place. The Runtime database can
    /// be away that long without a second start.
    /// </summary>
    private static readonly TimeSpan RetiredRowWindow = TimeSpan.FromDays(7);

    private readonly WorkerRoot _root = deletion.Root;

    /// <summary>False when the workflow is no longer what the command was decided on, or still has work. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, RootRetirement deletion, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new DeletionWriter(db, engine, deletion).TrySaveAsync(token);
    }

    /// <summary>
    /// Deletes what the ended workflows <paramref name="ids"/> leave behind. Of their own rows only the identity, status and end remain, until
    /// <paramref name="now"/> plus a week.
    /// </summary>
    internal static async Task RetireAsync(EngineDialect dialect, ActorFoundationDbContext engine, string tenant, string[] ids, string[] references, long now,
        CancellationToken token)
    {
        var until = now + (long)RetiredRowWindow.TotalMilliseconds;
        await engine.Set<StoredActor>().Where(row => ids.Contains(row.Id)).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Retired, true).SetProperty(row => row.State, "null").SetProperty(row => row.StateVersion, 1)
            .SetProperty(row => row.StateWire, (byte[]?)null).SetProperty(row => row.Header, (string?)null).SetProperty(row => row.Fault, (string?)null)
            .SetProperty(row => row.Model, "").SetProperty(row => row.Definition, "").SetProperty(row => row.Parent, (string?)null)
            .SetProperty(row => row.History, (int)History.Minimal).SetProperty(row => row.NextJobGeneration, (long?)null)
            .SetProperty(row => row.Suspended, false)
            // MySQL assigns from left to right, so the revision that the others start from changes last.
            .SetProperty(row => row.WriteRevision, row => row.Revision + 1).SetProperty(row => row.Revision, row => row.Revision + 1)
            .SetProperty(row => row.KeepUntil, until), token);

        await dialect.OfWorkflows<PlaybackScopeEntity>(engine, ids).ExecuteDeleteAsync(token);
        await dialect.OfWorkflows<PlaybackActivityEntity>(engine, ids).ExecuteDeleteAsync(token);
        await dialect.OfWorkflows<PlaybackGapEntity>(engine, ids).ExecuteDeleteAsync(token);
        await dialect.OfWorkflows<JournalEntryEntity>(engine, ids).Where(row => row.Revision > 0).ExecuteDeleteAsync(token);
        await engine.Set<TerminalOutputEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<RecordedValueEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<RecordedValueReadEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<ActorListItemEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<ExclusiveStartEntity>().Where(row => row.Tenant == tenant && references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<ParkSkippedEventEntity>().Where(row => references.Contains(row.Reference)).ExecuteDeleteAsync(token);
        await engine.Set<ScheduleLineageEntity>().Where(row => references.Contains(row.Reference))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Retired, true), token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HeldWorkflow.HoldAsync(db, engine, _root, token) is not { } workflow || workflow.Row.Revision != deletion.Current.Revision ||
            !await HasEndedItsWorkAsync(workflow.Row, token)) return false;
        var row = workflow.Row;
        var inbox = new WorkflowInbox(db, engine, row);
        var command = deletion.Command;
        var commandsOnly = row.Status == (int)InstanceStatus.Running && (row.Suspended || deletion.WithheldInputs);
        if (await inbox.SettleDueAsync(_root.Reference, [command.InboxKey], [command], null, commandsOnly, token) is null) return false;
        End(row);
        if (!await workflow.TrySaveAsync(token) || !await ClearInboxAsync(row, inbox, token)) return false;

        await RetireAsync(EngineDialect.For(db), engine, _root.Tenant, [row.Id], [_root.Reference], db.FencedAt, token);
        await AnswerCallersAsync(row, token);
        await inbox.SettleRestAsync(token);
        engine.Add(new JournalEntryEntity { Partition = row.Partition, Position = deletion.Position, Actor = row.Id, Revision = -1, Entries = """["delete"]""" });
        await engine.SaveChangesAsync(token);
        return true;
    }

    private async Task<bool> HasEndedItsWorkAsync(StoredActor row, CancellationToken token) =>
        row is { Jobs: null, Children: null, CustomHandles: null } && (row.Parent is null || row.TerminalRevision == row.Revision) &&
        !await engine.Set<StoredWait>().AnyAsync(wait => wait.Actor == row.Id, token);

    /// <summary>A workflow that has not ended yet ends now.</summary>
    private void End(StoredActor row)
    {
        if (row.TerminalAt is not null) return;
        if (row.ParkAt is null || deletion.Command.Operator?.RootThenDelete == true) row.Status = (int)InstanceStatus.Cancelled;
        (row.TerminalRevision, row.TerminalAt) = (row.Revision + 1, db.FencedAt);
        (row.ParkAt, row.ParkRevision, row.ParkClearing, row.ParkClearingKind, row.ParkCleared) = (null, null, null, null, null);
    }

    /// <summary>Clears what a parked workflow kept and what any other sent to itself. False when it still has other work.</summary>
    private async Task<bool> ClearInboxAsync(StoredActor row, WorkflowInbox inbox, CancellationToken token)
    {
        if (deletion.Command.Operator?.RootParkMark is not null)
        {
            await WorkflowInbox.DiscardAsync(inbox.Kept, db.FencedAt + deletion.Command.Operator.RootParkWindow!.Value, token);
            if (!await KeptPublication.AbandonAsync(db, engine, row, token)) return false;
        }
        else await inbox.DeleteOwnAsync(token);
        return !await inbox.HasOtherWorkAsync(token);
    }

    /// <summary>Everyone who still waits for an answer hears that the workflow is gone.</summary>
    private async Task AnswerCallersAsync(StoredActor row, CancellationToken token)
    {
        // The answers go to exactly these callers, so the addresses can't change before they are cleared.
        var waiting = await EngineDialect.For(db).Hold<StoredMessage>(engine,
            "\"Partition\" = {0} AND \"Target\" = {1} AND \"EventMatch\" IS NULL AND \"InboxScope\" = {2} AND NOT \"Done\" AND \"ReplyTo\" IS NOT NULL",
            row.Partition, row.Id, InboxKey.FoundationOccurrenceScope).AsNoTracking().ToListAsync(token);
        foreach (var message in waiting.OrderBy(message => message.Seq))
        {
            var stored = WorkflowInbox.ToKernel(message);
            var decoded = OperatorEnvelope.IsOccurrence(new(message.Id, message.InboxScope))
                ? OperatorRows.Decode(stored, _root.Reference)
                : DirectRows.Decode(stored, _root.Reference, replies: true, liveEventWaits: true, scheduleControls: true,
                    authoredEvents: true, publicEvents: true);
            if (decoded.ReplyTo is { } route) (db.RetiredReplies ??= []).Add(new(message.Id, new(route, _root.Tenant)));
        }
    }
}
