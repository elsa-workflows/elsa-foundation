using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;

namespace Elsa.Actors.Instances;

/// <summary>
/// The instances an owner has in memory for one period of ownership: one <see cref="Slot"/> per id, under the id as
/// it is spelled. <see cref="Evict"/> bounds the instances that stay in memory although their committed row is all
/// there is to them.
/// <para>
/// The order of its changes is behaviour: the Worker goes through the slots in the order of the dictionary, which
/// follows the order in which slots were added and removed.
/// </para>
/// <para>
/// Not thread-safe and takes no lock: it relies on the Worker.
/// </para>
/// </summary>
internal sealed class InstanceCache(Flaw flaws)
{
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    /// <summary>Every slot, by the id it is kept under.</summary>
    public IReadOnlyDictionary<string, Slot> ById => _slots;

    /// <summary>Every slot.</summary>
    public IReadOnlyCollection<Slot> All => _slots.Values;

    /// <summary>Goes through the ids and their slots without allocating, for a <c>foreach</c> over the cache itself.</summary>
    public Dictionary<string, Slot>.Enumerator GetEnumerator() => _slots.GetEnumerator();

    /// <summary>
    /// Keeps <paramref name="slot"/> under <paramref name="id"/>. Throws an <see cref="ArgumentException"/> when a slot
    /// is kept under that id.
    /// </summary>
    public void Add(string id, Slot slot) => _slots.Add(id, slot);

    /// <summary>Stops keeping the slot under <paramref name="id"/>, if one is kept under it.</summary>
    public void Remove(string id) => _slots.Remove(id);

    /// <summary>
    /// Removes evictable instances, the least recently used first: the ended ones above
    /// <paramref name="maxEndedInstances"/> (<see cref="WorkerOptions.MaxEndedInstances"/>), then, of all that are left,
    /// the ones above <paramref name="maxInstances"/> (<see cref="WorkerOptions.MaxInstances"/>). Returns how many it
    /// removed.
    /// </summary>
    public int Evict(int maxInstances, int maxEndedInstances)
    {
        var evicted = 0;
        var idle = _slots.Where(s => Evictable(s.Value)).ToList();
        var ended = idle.Where(s => Ended(s.Value)).ToList();
        if (ended.Count > maxEndedInstances)
        {
            foreach (var (id, _) in ended.OrderBy(s => s.Value.Used).Take(ended.Count - maxEndedInstances).ToList())
            {
                Remove(id);
                evicted++;
            }
            idle = _slots.Where(s => Evictable(s.Value)).ToList();
        }
        foreach (var (id, _) in idle.OrderBy(s => s.Value.Used).Take(idle.Count - maxInstances).ToList())
        {
            Remove(id);
            evicted++;
        }
        return evicted;
    }

    /// <summary>
    /// Evictable: its committed row is all there is to it. Not while a turn or commit is in flight (a load would read
    /// the row before that commit), not while messages wait for it, not while a caller waits for its output.
    /// </summary>
    private bool Evictable(Slot slot) => slot.Loaded && (!slot.Busy || (flaws & Flaw.EvictBusy) != 0) && IsOnlyItsRow(slot);

    /// <summary>Whether nothing would be lost if the instance were read from the store again.</summary>
    internal static bool IsOnlyItsRow(Slot slot) => slot.Inbox.Count == 0 && slot.Replies.Count == 0 && !slot.Unwritten && !slot.DetachedAuthoredTurn;

    /// <summary>
    /// Ended: its committed row has a final status, or is a retired predecessor. It takes no more turns, so the ended
    /// ones have a limit of their own, which applies whatever room the limit for all instances leaves.
    /// </summary>
    private static bool Ended(Slot slot) => slot.Row is { } row && (row.Retired || row.Status != InstanceStatus.Running);
}
