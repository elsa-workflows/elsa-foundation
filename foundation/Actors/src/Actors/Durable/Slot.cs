namespace Elsa.Actors.Durable;

internal sealed class Slot
{
    public HashSet<string>? Aliases; // resolved database spellings, retained only while this slot is cached; InstanceCache alone writes it
    public long PoisonAt = long.MaxValue; // owner-published due boundary; callbacks never scan the mutable inbox
    public int PendingJobRestrictions; // synchronized with physical driver entry by locking this slot
    public long RunnableCreation = -1; // checked at physical entry, including after waiting on a scheduler
    public bool? WithheldAtCheckpoint; // null if another actor's trial deferred publication
    public long ActiveCreation;    // volatile latch captured by background drivers; retired/missing is -1
    public InstanceRow? Row;        // committed actor row or retired lifecycle predecessor
    public InstanceRow? CurrentRow => Row is { Retired: false } row ? row : null;
    public Message? Starting;     // semantic creation envelope, including a failed initial turn; excludes transport retry identity
    public object? State;           // the live state between turns, equal to Row.State
    public object? Memory;          // what the last committed turn left beside its state; gone with this memory
    public bool Loaded, Busy, DeferredFresh, DetachedAuthoredTurn;
    public long WrittenDuringAliasRead; // current lookup whose snapshot this slot's commit can invalidate
    public long AbsentAt; // date of an alias-aware absence, whether observed or locally minted
    public long Comparison; // latest accepted provider lookup that included this canonical slot
    public bool Driving;            // a model turn, as distinct from a queued commit, is in flight
    public Task? EnteredTurn;        // completion queues the outcome for a graceful shutdown drain
    public long TurnFence;          // invalidates an uncommitted turn during graceful stand-down
    public Action? RollbackTurn;    // abandon a failed unit without restarting unrelated physical work
    public Action? UndoTurn;        // unwind only the invalidated turn's provisional cancellations
    public long Used;               // when a turn last started or it was loaded: the least recent idle one goes first
    public readonly List<Delivery> Inbox = [];
    public object? Ambient;                         // from the starter on this node; gone with this memory
    public readonly HashSet<LiveReplyRoute> Replies = [];   // callers waiting for what the instance emits
    public Message? UnwrittenCreator;                // optional observer: selected birth until its first physical disposition
    public bool Unwritten;                          // decision 4: Row is in memory only, never written
    public long Until;                              // and may stay so until then
    public object? Pending;                         // the history its turns in memory left, the actor type's
}
