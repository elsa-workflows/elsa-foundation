using Microsoft.EntityFrameworkCore;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Ends a parked workflow, in the open transaction of <paramref name="db"/>, and clears what it kept. When that is too much for one transaction, this
/// one clears the first page and sends the workflow a command that clears the next one.
/// </summary>
internal sealed class ParkEndWriter(ActorDb db, DbContext engine, RootParkEnd end)
{
    private readonly EndParkedActor _decision = end.Decision;
    private readonly Message _command = WithoutParkFacts(end.Decision.Operator);

    /// <summary>False when the workflow is no longer what the command was decided on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(ActorDb db, RootParkEnd end, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new ParkEndWriter(db, engine, end).TrySaveAsync(token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HeldWorkflow.HoldAsync(db, engine, end.Root, token) is not { } workflow || workflow.Row.Revision != _decision.Revision) return false;
        var inbox = new WorkflowInbox(db, engine, workflow.Row);
        // The parent's request to end was given the park only after it was read.
        var command = ChildRows.IsTerminate(_command) ? _command with { Operator = null } : _command;
        if (await inbox.SettleDueAsync(end.Root.Reference, [command.InboxKey], [command], end.SelfIssuer, commandsOnly: false, token) is null) return false;
        (workflow.Row.Revision, workflow.Row.WriteRevision) = (end.JournalRevision, end.JournalRevision);
        return _decision.Page is { } page ? await ClearPageAsync(workflow, inbox, page, token) : await EndAsync(workflow, inbox, token);
    }

    private long Until => db.FencedAt + _command.Operator!.RootParkWindow!.Value;

    private async Task<bool> ClearPageAsync(HeldWorkflow workflow, WorkflowInbox inbox, int page, CancellationToken token)
    {
        var row = workflow.Row;
        var begins = row.ParkClearing is null;
        var last = await inbox.Kept.OrderBy(message => message.Seq).Skip(page - 1).Select(message => message.Seq).FirstAsync(token);
        await WorkflowInbox.DiscardAsync(inbox.Kept.Where(message => message.Seq <= last), Until, token);
        (row.ParkClearing, row.ParkClearingKind, row.ParkCleared) = (_command.Id, _command.Kind, (row.ParkCleared ?? 0) + page);
        await inbox.AddAsync(CommandRefusalWriter.NextAttempt(db, end.Root, _command, delay: 0), token);
        if (!await workflow.TrySaveAsync(token)) return false;
        // The workflow takes nothing but commands from now on.
        await (begins ? inbox.ReadAllAgainAsync(token) : inbox.ReadAgainAfterParkAsync(token));
        return true;
    }

    private async Task<bool> EndAsync(HeldWorkflow workflow, WorkflowInbox inbox, CancellationToken token)
    {
        var row = workflow.Row;
        var failedResult = row.ParkJobResult;
        End(row);
        if (!await workflow.TrySaveAsync(token) || !await KeptPublication.AbandonAsync(db, engine, row, token)) return false;

        await WorkflowInbox.DiscardAsync(inbox.Kept, Until, token);
        await inbox.DeleteTimersAsync(token);
        if (failedResult is not null) await new JobMessages(EngineDialect.For(db), engine, row.Id).DeleteFailedResultAsync(failedResult, token);
        return await ChildWriter.TrySaveAsync(db, engine, end.Root.Tenant, end.ChildEffects, token);
    }

    private void End(StoredActor row)
    {
        (row.Status, row.Suspended) = ((int)(_decision.StaysFailed ? InstanceStatus.Faulted : InstanceStatus.Cancelled), _decision.StaysFailed && row.Suspended);
        (row.Jobs, row.Children) = (null, null);
        (row.TerminalRevision, row.TerminalAt) = (end.JournalRevision, db.FencedAt);
        (row.ParkAt, row.ParkRevision, row.ParkJobResult) = (null, null, null);
        (row.ParkClearing, row.ParkClearingKind, row.ParkCleared) = (null, null, null);
    }
}
