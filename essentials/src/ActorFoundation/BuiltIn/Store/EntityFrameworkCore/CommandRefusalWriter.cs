using Kernel.Foundation.Hosting;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Refuses an operator's command, in the open transaction of its <see cref="KernelDb"/>: the command is settled, and the workflow goes on as it was.
/// Each method returns false when the workflow is no longer what the refusal was decided on. The caller then rolls back.
/// </summary>
internal static class CommandRefusalWriter
{
    internal static Task<bool> TrySaveAsync(KernelDb db, RecoveredParkRefusal refusal, CancellationToken token) =>
        TrySaveAsync(db, refusal.Root, refusal.Command, refusal.Issue, refusal.Suspended || refusal.WithheldInputs,
            row => row.Revision == refusal.Expected && row.Status == (int)InstanceStatus.Running && row.ParkAt is null &&
                row.Suspended == refusal.Suspended,
            (row, _) =>
            {
                (row.Revision, row.WriteRevision) = (refusal.JournalRevision, refusal.JournalRevision);
                return Task.CompletedTask;
            }, token);

    internal static Task<bool> TrySaveAsync(KernelDb db, LiveCompoundRefusal refusal, CancellationToken token) =>
        TrySaveAsync(db, refusal.Root, refusal.Command, refusal.Issue, refusal.Current.Suspended || refusal.Withheld,
            row => row.Status == (int)InstanceStatus.Running && row.ParkAt is null && refusal.Current ==
                new LiveCompoundRoot(row.Revision, row.Suspended, row.Jobs!, row.NextJobGeneration, row.Header!, row.Fault),
            (_, _) => Task.CompletedTask, token);

    internal static async Task<bool> TrySaveAsync(KernelDb db, RootParkedRefusal refusal, CancellationToken token)
    {
        var (command, mark) = (refusal.Command, refusal.Command.Operator?.RootParkMark);
        return await refusal.MatchesProtectionRefusalsAsync(db, token) &&
            await TrySaveAsync(db, refusal.Root, command, refusal.Issue, commandsOnly: false,
                row => row.Revision == refusal.Expected && row.Status == (int)InstanceStatus.Faulted && row.ParkAt is not null &&
                    row.Suspended == refusal.Suspended && (!refusal.Retries || row.ParkClearing == command.Id &&
                        row.ParkClearingKind == command.Kind && row.ParkAt == mark!.At && row.ParkRevision == mark.Revision),
                async (row, inbox) =>
                {
                    (row.Revision, row.WriteRevision) = (refusal.JournalRevision, refusal.JournalRevision);
                    if (refusal.Stops) (row.ParkClearing, row.ParkClearingKind, row.ParkCleared) = (null, null, null);
                    else if (refusal.ProtectionRefusals is { } refusals)
                        await inbox.AddAsync(NextAttempt(db, refusal.Root, command, ParkRetryDelay(refusals)), token);
                }, token);
    }

    private static async Task<bool> TrySaveAsync(KernelDb db, WorkerRoot root, Message command, FoundationSelfIssuer? issuer, bool commandsOnly,
        Func<StoredActor, bool> isExpected, Func<StoredActor, WorkflowInbox, Task> update, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        if (await HeldWorkflow.HoldAsync(db, engine, root, token) is not { } workflow || !isExpected(workflow.Row)) return false;
        var inbox = new WorkflowInbox(db, engine, workflow.Row);
        if (await inbox.SettleDueAsync(root.Reference, [command.InboxKey], [command], issuer, commandsOnly, token) is null) return false;
        await update(workflow.Row, inbox);
        return await workflow.TrySaveAsync(token);
    }

    /// <summary>The deletion of a parked workflow could not read whether something protects it. It tries its last step again later.</summary>
    private static StoredMessage NextAttempt(KernelDb db, WorkerRoot root, Message command, long delay)
    {
        var (mark, window) = (command.Operator!.RootParkMark!, command.Operator.RootParkWindow!.Value);
        var (id, header) = OperatorEnvelope.ClearControl(root.Reference, command.Id, command.Kind, mark, window, command.Operator.RootThenDelete);
        return new()
        {
            Id = id, InboxScope = InboxKey.FoundationOccurrenceScope, Kind = command.Kind, Start = header,
            Due = db.FencedAt + delay, KeepUntil = db.FencedAt + window
        };
    }
}
