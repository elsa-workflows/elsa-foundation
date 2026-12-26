using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Turns;

/// <summary>
/// The order in which a workflow takes its waiting messages where inbox order alone does not decide it. Normally a
/// workflow takes its messages in inbox order and a command ends the sequence. A command becomes a cut that messages
/// are compared with only when that order cannot be trusted: after a takeover, during the trial of a suspect message, and while a
/// parked workflow recovers. The Worker decides when that is; these rules compare one message with one workflow in
/// memory. They read their arguments and change nothing, so any thread may call them that may read those arguments.
/// </summary>
internal static class InputOrder
{
    /// <summary>
    /// Whether a message counts as having arrived before a command (<see cref="Message.IsControl"/>). The command cuts
    /// the inbox at the moment it became due, or was first seen when it has no due time.
    /// </summary>
    private static bool BeforeCut(Delivery item, Delivery control)
    {
        // This completion already reached a turn. Its replacement's insertion sequence cannot move it behind
        // the cut. A held completion still needs an eligible stimulus, so a command can pass a lone Hold.
        if (item.Message.FoundationHeldJobResult) return true;
        var at = control.Message.Due ?? control.ObservedAt;
        // A driver's result becomes input when it is ready. Its persisted row is the ticket for
        // running the job; that row cannot prove the result existed before a command.
        if (item.CompletedOrder != 0)
            return item.CompletedAt < at || item.CompletedAt == at && item.CompletedOrder < control.ObservedOrder;
        // Only Flaw.JobPoisonAsError produces this: the error of an exhausted ticket, made up on poll. Its first
        // observation is the evidence that the error was ready, even when the ticket is much older.
        var orderedRows = item.Original is null && item.Durable && control.Durable;
        var earlier = orderedRows ? item.Seq < control.Seq : item.ObservedOrder < control.ObservedOrder;
        // Durable sequence proves an earlier immediate input was accepted before the command. An earlier timer
        // also precedes it once due, even when the first poll happens after both maturities.
        if (orderedRows && earlier)
            return item.Message.Due is not { } durableDue || durableDue <= at;
        if (item.ObservedAt > at || (item.ObservedAt == at && !earlier)) return false;
        if (item.Message.Due is not { } due) return true;
        return due == at ? earlier : due < at;
    }

    /// <summary>
    /// The command that cuts the inbox, of the commands that are due: the one that became due first. Of those due at the
    /// same moment, rows go by the order in which they were written and messages in memory by when the worker first saw
    /// them; a row and a message in memory are compared by when the worker first saw each, because a message in memory
    /// has no place among the rows.
    /// </summary>
    public static Delivery? EarliestCommand(IEnumerable<Delivery> due)
    {
        Delivery? durable = null, local = null;
        var earliest = long.MaxValue;
        foreach (var item in due)
        {
            var at = item.Message.Due ?? item.ObservedAt;
            if (at > earliest) continue;
            if (at < earliest)
            {
                earliest = at;
                durable = local = null;
            }
            if (item.Durable)
            {
                if (durable is null || item.Seq < durable.Seq) durable = item;
            }
            else if (local is null || item.ObservedOrder < local.ObservedOrder) local = item;
        }
        if (durable is null) return local;
        return local is not null && local.ObservedOrder < durable.ObservedOrder ? local : durable;
    }

    /// <summary>
    /// Whether the workflow takes a message before the command that cuts its inbox. Without such a command every
    /// message is in front, and a command is never in front of another.
    /// </summary>
    public static bool BeforeRecoveryControl(Delivery item, Delivery? control) =>
        control is null || !item.Message.IsControl && BeforeCut(item, control);

    /// <summary>
    /// The release whose inputs the workflow still has to take: that of its open recovery from a park, or of a finished
    /// recovery whose inputs are not all taken yet.
    /// </summary>
    public static ParkRelease? RecoveryRelease(InstanceRow? row) => row is { ParkRecovery: not null }
        ? new ParkRelease(row.Creation, row.ParkResolutionGeneration) : row?.ParkCohort;

    /// <summary>
    /// Whether a message is one of the inputs that <see cref="RecoveryRelease"/> released. A recovering workflow takes
    /// those first, in <see cref="RecoveryOrder"/>. Tickets of engine work (jobs, event reads, publications) are released too but are
    /// not inputs.
    /// </summary>
    public static bool CohortInput(Delivery item, Slot slot) => item.ReleasedBy is { } tag &&
        tag == RecoveryRelease(slot.CurrentRow) && !ParkRecoveryCredit.IsTicket(item.Message.Kind);

    /// <summary>A message's place among the inputs a recovery released: the order of their rows in the store.</summary>
    public static ParkPageCursor RecoveryOrder(Delivery item) => new(item.Seq, item.Message.InboxKey);

    /// <summary>The order of two inputs of a recovering workflow: released inputs first, in the order of their rows, then the rest in inbox order.</summary>
    public static int CompareRecoveryInputs(Delivery left, Delivery right, Slot slot)
    {
        var leftCohort = CohortInput(left, slot);
        var rightCohort = CohortInput(right, slot);
        if (leftCohort != rightCohort) return leftCohort ? -1 : 1;
        return leftCohort ? RecoveryOrder(left).CompareTo(RecoveryOrder(right)) : left.InboxOrder.CompareTo(right.InboxOrder);
    }

    /// <summary>
    /// Whether a message must wait for a park to be resolved. While the workflow recovers, everything waits that this
    /// recovery did not release, and all of it while the workflow is not running. While a park is cleared, only what an
    /// earlier resolution in the same run released waits. Commands never wait.
    /// </summary>
    public static bool WithheldByDrain(Delivery item, Slot slot)
    {
        if (item.Message.IsControl || slot.CurrentRow is not { } row) return false;
        if (row.ParkRecovery is not null)
            return row.Status != InstanceStatus.Running || item.ReleasedBy != RecoveryRelease(row);
        // Clearing pages own the kept rows. A pending release from an earlier Park settles after Complete.
        return row.ParkDiscard is not null && EarlierParkRelease(item, row);
    }

    /// <summary>Whether a message was released by an earlier resolution of a park in this same run than the one under way now.</summary>
    public static bool EarlierParkRelease(Delivery item, InstanceRow row) => item.ReleasedBy is { } prior &&
        prior.Creation == row.Creation && prior.Generation < row.ParkResolutionGeneration;
}
