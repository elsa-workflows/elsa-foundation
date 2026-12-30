using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;

namespace Elsa.Actors.Instances;

/// <summary>
/// The instances an owner has in memory for one period of ownership: one <see cref="Slot"/> per id. Two ids can
/// name one instance: a store can resolve several spellings of an id to it. When a lookup shows that the store
/// knows the instance of a slot under another id, <see cref="Redirect"/> leaves one slot, under the store's id, and
/// makes the id asked for an alias of it, which <see cref="Canonical"/> resolves.
/// <para>
/// It keeps two rules. A redirect carries a slot's aliases along and removing a slot removes them. And
/// <see cref="Evict"/> bounds the instances that stay in memory although their committed row is all there is to them.
/// </para>
/// <para>
/// The order of its changes is behaviour: the Worker goes through the slots in the order of the dictionary, which
/// follows the order in which slots were added and removed.
/// </para>
/// <para>
/// Not thread-safe and takes no lock: like every field of <c>WorkerMemory</c> it relies on the Worker.
/// </para>
/// </summary>
internal sealed class InstanceCache(Flaw flaws)
{
    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);

    /// <summary>Every slot, by the id it is kept under.</summary>
    public IReadOnlyDictionary<string, Slot> ById => _slots;

    /// <summary>Every slot.</summary>
    public IReadOnlyCollection<Slot> All => _slots.Values;

    /// <summary>Goes through the ids and their slots without allocating, for a <c>foreach</c> over the cache itself.</summary>
    public Dictionary<string, Slot>.Enumerator GetEnumerator() => _slots.GetEnumerator();

    /// <summary>The id that <paramref name="target"/> is an alias of, or else <paramref name="target"/> itself.</summary>
    public string Canonical(string target) => _aliases.GetValueOrDefault(target, target);

    /// <summary>
    /// Keeps <paramref name="slot"/> under <paramref name="id"/>. Throws an <see cref="ArgumentException"/> when a slot
    /// is kept under that id.
    /// </summary>
    public void Add(string id, Slot slot) => _slots.Add(id, slot);

    /// <summary>
    /// The store knows the instance that was asked for as <paramref name="requested"/> under
    /// <paramref name="canonical"/>, and <paramref name="source"/> is the slot kept under
    /// <paramref name="requested"/>. Returns the slot kept under <paramref name="canonical"/>, which is
    /// <paramref name="source"/> when none was kept under it. When the two ids differ, nothing is kept under
    /// <paramref name="requested"/> any more, it and the aliases of <paramref name="source"/> are aliases of
    /// <paramref name="canonical"/>, and <paramref name="canonical"/> itself is an alias no longer. The contents of the
    /// two slots are the caller's to merge.
    /// </summary>
    public Slot Redirect(string requested, string canonical, Slot source)
    {
        if (!_slots.TryGetValue(canonical, out var slot)) _slots[canonical] = slot = source;
        if (requested == canonical) return slot;
        _slots.Remove(requested);
        // A formerly canonical name may already own aliases. Redirect each of them
        // directly to the new canonical slot, which also owns their eventual eviction.
        var aliases = slot.Aliases ??= [];
        if (source.Aliases is { } earlier)
        {
            foreach (var alias in earlier) _aliases[alias] = canonical;
            if (slot != source) aliases.UnionWith(earlier);
        }
        aliases.Remove(canonical);
        _aliases.Remove(canonical);
        aliases.Add(requested);
        _aliases[requested] = canonical;
        return slot;
    }

    /// <summary>
    /// Stops keeping the slot under <paramref name="id"/>, and its aliases with it. False when no slot is kept under
    /// <paramref name="id"/>.
    /// </summary>
    public bool Remove(string id)
    {
        if (!_slots.Remove(id, out var slot)) return false;
        if (slot.Aliases is not { } aliases) return true;
        foreach (var alias in aliases) _aliases.Remove(alias);
        return true;
    }

    /// <summary>Forgets every alias of an id for which <paramref name="gone"/> holds.</summary>
    public void RemoveAliasesTo(Func<string, bool> gone)
    {
        foreach (var alias in _aliases.Where(a => gone(a.Value)).Select(a => a.Key).ToList()) _aliases.Remove(alias);
    }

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
    private bool Evictable(Slot slot) => slot.Loaded && (!slot.Busy || (flaws & Flaw.EvictBusy) != 0) && slot.Inbox.Count == 0 &&
        slot.Replies.Count == 0 && !slot.Unwritten && !slot.DetachedAuthoredTurn;

    /// <summary>
    /// Ended: its committed row has a final status, or is a retired predecessor. It takes no more turns, so the ended
    /// ones have a limit of their own, which applies whatever room the limit for all instances leaves.
    /// </summary>
    private static bool Ended(Slot slot) => slot.Row is { } row && (row.Retired || row.Status != InstanceStatus.Running);
}
