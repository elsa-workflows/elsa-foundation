using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Turns;

/// <summary>
/// The order in which a workflow takes its waiting messages where arrival order alone does not decide it: around a
/// command, and while a parked workflow recovers. These are rules over one message and one workflow in memory. They
/// read their arguments and change nothing, so any thread may call them that may read those arguments.
/// </summary>
internal static class InputOrder
{
    /// <summary>
    /// Whether a message counts as having arrived before a command (suspend, resume, terminate, delete, drain), so that
    /// the workflow takes it before the command. The command cuts the inbox at the moment it became due, or was first
    /// seen when it has no due time.
    /// </summary>
    internal static bool BeforeCut(Delivery item, Delivery control)
    {
        // This completion already reached a turn. Its replacement's insertion sequence cannot move it behind
        // the cut. A held completion still needs an eligible stimulus, so a command can pass a lone Hold.
        if (item.Message.FoundationHeldJobResult) return true;
        var at = control.Message.Due ?? control.ObservedAt;
        // A driver's result becomes input when it is ready. Its persisted row is the ticket for
        // running the job; that row cannot prove the result existed before a command.
        if (item.CompletedOrder != 0)
            return item.CompletedAt < at || item.CompletedAt == at && item.CompletedOrder < control.ObservedOrder;
        // An exhausted ticket's error is synthesized on poll. Its first observation is the
        // available evidence that the error was ready, even when the ticket itself is much older.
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

    /// <summary>Whether a message goes in front of the command that bounds the turn, if there is one. A command is never in front of another.</summary>
    internal static bool BeforeRecoveryControl(Delivery item, Delivery? control) =>
        control is null || !item.Message.IsControl && BeforeCut(item, control);

    /// <summary>
    /// The release whose inputs the workflow still has to take: that of its open recovery from a park, or of a finished
    /// recovery whose inputs are not all taken yet.
    /// </summary>
    internal static ParkRelease? RecoveryRelease(InstanceRow? row) => row is { ParkRecovery: not null }
        ? new ParkRelease(row.Creation, row.ParkResolutionGeneration) : row?.ParkCohort;

    /// <summary>Whether a message is one of the inputs of that release. Those are taken first, in the order they were parked.</summary>
    internal static bool CohortInput(Delivery item, Slot slot) => item.ReleasedBy is { } tag &&
        tag == RecoveryRelease(slot.CurrentRow) && !ParkRecoveryCredit.IsTicket(item.Message.Kind);

    /// <summary>A message's place among the inputs a recovery released.</summary>
    internal static ParkPageCursor RecoveryOrder(Delivery item) => new(item.Seq, item.Message.InboxKey);

    /// <summary>The order of two inputs of a recovering workflow: released inputs first, in their parked order, then the rest in inbox order.</summary>
    internal static int CompareRecoveryInputs(Delivery left, Delivery right, Slot slot)
    {
        var leftCohort = CohortInput(left, slot);
        var rightCohort = CohortInput(right, slot);
        if (leftCohort != rightCohort) return leftCohort ? -1 : 1;
        return leftCohort ? RecoveryOrder(left).CompareTo(RecoveryOrder(right)) : left.InboxOrder.CompareTo(right.InboxOrder);
    }

    /// <summary>
    /// Whether a message must wait because the workflow is clearing or recovering from a park and the message is not part
    /// of that. Commands are never withheld.
    /// </summary>
    internal static bool WithheldByDrain(Delivery item, Slot slot)
    {
        if (item.Message.IsControl || slot.CurrentRow is not { } row) return false;
        if (row.ParkRecovery is not null)
            return row.Status != InstanceStatus.Running || item.ReleasedBy != RecoveryRelease(row);
        // Clearing pages own the kept rows. A pending release from an earlier Park settles after Complete.
        return row.ParkDiscard is not null && EarlierParkRelease(item, row);
    }

    /// <summary>Whether a message was released by an earlier park of this same run than the one being resolved now.</summary>
    internal static bool EarlierParkRelease(Delivery item, InstanceRow row) => item.ReleasedBy is { } prior &&
        prior.Creation == row.Creation && prior.Generation < row.ParkResolutionGeneration;
}
