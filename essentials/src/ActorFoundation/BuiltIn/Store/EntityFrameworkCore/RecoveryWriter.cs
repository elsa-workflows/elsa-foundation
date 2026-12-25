using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Resumes a parked workflow, in the open transaction of <paramref name="db"/>: the workflow runs again from the state it had before it failed, and
/// receives the messages that arrived while it was parked before any other.
/// </summary>
internal sealed class RecoveryWriter(KernelDb db, ActorFoundationDbContext engine, RootParkRecover recovery)
{
    private readonly WorkerRoot _root = recovery.Root;

    /// <summary>False when the workflow is no longer what the recovery was decided on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, RootParkRecover recovery, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new RecoveryWriter(db, engine, recovery).TrySaveAsync(token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HeldWorkflow.HoldAsync(db, engine, _root, token) is not { } workflow || workflow.Row.Revision != recovery.Expected) return false;
        var row = workflow.Row;
        var inbox = new WorkflowInbox(db, engine, row);
        var command = recovery.Command;
        if (await inbox.SettleDueAsync(_root.Reference, [command.InboxKey], [command], recovery.SelfIssuer, commandsOnly: false, token) is null) return false;
        if (recovery.Skipped is { EventKey: { } key, EventWait: { } wait, EventId: { } @event }) await SkipEventAsync(key, wait, @event, token);
        await KeptPublication.PublishAgainAsync(db, engine, row, token);
        var failedResult = row.ParkJobResult;
        Resume(row);
        if (!await workflow.TrySaveAsync(token)) return false;
        foreach (var timer in recovery.Rearms)
        {
            // The timers keep their order. EF writes the rows of one save in any order.
            await inbox.AddTimerAgainAsync(timer, recovery.JournalRevision, token);
            await engine.SaveChangesAsync(token);
        }
        if (failedResult is not null) await new JobMessages(EngineDialect.For(db), engine, row.Id).DeleteFailedResultAsync(failedResult, token);

        var until = db.FencedAt + command.Operator!.RootParkWindow!.Value;
        await DeliverAgainAsync(inbox, row.ParkGeneration, until, token);
        await WorkflowInbox.DiscardAsync(inbox.Kept, until, token);
        await inbox.ReadAllAgainAsync(token);
        return true;
    }

    private void Resume(StoredActor row)
    {
        (row.Status, row.Fault) = ((int)InstanceStatus.Running, null);
        row.Jobs = JobMessages.WithoutFailed(row.Jobs, row.Id, row.ParkJobResult);
        (row.Revision, row.WriteRevision) = (recovery.JournalRevision, recovery.JournalRevision);
        (row.ParkAt, row.ParkRevision, row.ParkJobResult) = (null, null, null);
        row.ParkGeneration++;
    }

    /// <summary>Delivers what arrived while the workflow was parked, and the message on which it failed when the operator asked for that.</summary>
    private Task<int> DeliverAgainAsync(WorkflowInbox inbox, long generation, long until, CancellationToken token)
    {
        var (failed, scope) = (recovery.Retried?.Id, recovery.Retried?.Scope);
        return inbox.Kept.Where(row => row.KeptBy == (short)ParkKeepReason.Arrived || row.Id == failed && row.InboxScope == scope)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, false).SetProperty(row => row.KeptBy, (short?)null)
                .SetProperty(row => row.Seen, 0).SetProperty(row => row.Trial, 0).SetProperty(row => row.Attempts, 0)
                .SetProperty(row => row.ReleasedBy, generation)
                .SetProperty(row => row.KeepUntil, row => row.InboxScope == RootSelfScope ? null : until), token);
    }

    /// <summary>Remembers the event that the operator did not deliver again, so that a repeated one does not reach the same wait either.</summary>
    private async Task SkipEventAsync(string key, string wait, string @event, CancellationToken token)
    {
        var skipped = new ParkSkippedEventEntity
        {
            Reference = _root.Reference, Key = key, Wait = wait, Event = FoundationRootCreator.OperationDigest(@event)
        };
        if (await engine.Set<ParkSkippedEventEntity>().FindAsync([skipped.Reference, skipped.Key, skipped.Wait, skipped.Event], token) is null)
            engine.Add(skipped);
    }
}
