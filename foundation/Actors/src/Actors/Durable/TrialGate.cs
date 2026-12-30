using Elsa.Actors.Partitions;

namespace Elsa.Actors.Durable;

/// <summary>
/// One per process. At most one of its workers has a trial in flight, and then the others start nothing. A death kills
/// every partition the process holds, so a trial in one of a worker's partitions holds back its other partitions too.
/// Within a worker, the trial filters of <c>ReadyForTurns</c> and <c>RunTurn</c> enforce that
/// (<see cref="Flaw.TrialSparesOtherPartitions"/> breaks them); <see cref="Flaw.TrialPerPartition"/> gives each worker its
/// own gate, which is per partition only while a worker owns one, as on a store without owned sets. A reset releases the
/// gate, so a trial in a partition the worker dropped gates nothing it took back.
/// </summary>
internal sealed class TrialGate
{
    // Each selection owns its ordered array. Published arrays are never modified.
    private sealed record Selection(Worker Owner, Delivery[] Tickets);
    private Selection? _selection;

    internal bool Idle => Volatile.Read(ref _selection) is null;
    internal bool Blocks(Worker worker) => Volatile.Read(ref _selection) is { } active && active.Owner != worker;
    internal IReadOnlyList<Delivery> Selected(Worker worker) =>
        Volatile.Read(ref _selection) is { } active && active.Owner == worker ? active.Tickets : [];
    internal bool Allows(Worker worker, Delivery ticket) =>
        Volatile.Read(ref _selection) is not { } active || active.Owner == worker && active.Tickets.Contains(ticket);

    internal bool TryBegin(Worker worker, List<Delivery> tickets) =>
        Interlocked.CompareExchange(ref _selection, new(worker, tickets.ToArray()), null) is null;

    internal void Finished(Worker worker, Delivery ticket)
    {
        while (Volatile.Read(ref _selection) is { } active && active.Owner == worker && active.Tickets.Contains(ticket))
        {
            var remaining = active.Tickets.Where(t => t != ticket).ToArray();
            if (Interlocked.CompareExchange(ref _selection, remaining.Length == 0 ? null : new(worker, remaining), active) == active)
                return;
        }
    }
}
