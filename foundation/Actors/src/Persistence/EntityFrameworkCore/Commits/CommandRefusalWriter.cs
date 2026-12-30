using static Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Refuses an operator's command, in the open transaction of its <see cref="ActorDb"/>: the command is settled, and the workflow goes on as it was.
/// </summary>
internal static class CommandRefusalWriter
{
    /// <summary>False when the workflow is no longer what the refusal was decided on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(ActorDb db, OperatorCommandRefusal refusal, CancellationToken token)
    {
        var (root, decision) = (refusal.Root, refusal.Decision);
        var command = WithoutParkFacts(decision.Operator);
        await using var engine = EngineDialect.For(db).Open(db);
        if (await HeldWorkflow.HoldAsync(db, engine, root, token) is not { } workflow || workflow.Row.Revision != decision.Revision) return false;
        var row = workflow.Row;
        var inbox = new WorkflowInbox(db, engine, row);
        if (await inbox.SettleDueAsync(root.Reference, [command.InboxKey], [command], refusal.SelfIssuer, decision.CommandsOnly, token) is null) return false;
        (row.Revision, row.WriteRevision) = (refusal.JournalRevision, refusal.JournalRevision);
        if (decision.StopsClearing) (row.ParkClearing, row.ParkClearingKind, row.ParkCleared) = (null, null, null);
        if (decision.RetryDelay is { } delay) await inbox.AddAsync(NextAttempt(db, root, command, delay), token);
        if (!await workflow.TrySaveAsync(token)) return false;
        if (row.ParkAt is not null) await inbox.ReadAgainAfterParkAsync(token);
        return true;
    }

    /// <summary>The message that lets the end of a parked workflow go on after <paramref name="delay"/>, with the next page of what it kept.</summary>
    internal static StoredMessage NextAttempt(ActorDb db, WorkerRoot root, Message command, long delay)
    {
        var (mark, window) = (command.Operator!.RootParkMark!, command.Operator.RootParkWindow!.Value);
        var (id, header) = OperatorEnvelope.ClearControl(root.Reference, command.Id, command.Kind, mark, window, command.Operator.RootThenDelete);
        return new()
        {
            Id = id, InboxScope = InboxKey.OccurrenceScope, Kind = command.Kind, Start = header,
            Due = db.FencedAt + delay, KeepUntil = db.FencedAt + window
        };
    }
}
