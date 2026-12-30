using Elsa.Actors.Durable;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Inbox;

/// <summary>
/// The messages an owner holds in memory for one period of ownership, each under its id, and three groups among
/// them that the Worker goes through without reading every message:
/// <list type="bullet">
/// <item><see cref="TimedJobs"/>: what the Worker reads when it looks for jobs whose deadline has passed.</item>
/// <item><see cref="Meets"/>: the tickets that ask the owner to read or publish events, in the order they came,
/// except that <see cref="RotateNextEventStep"/> moves the step it returns to the end.</item>
/// <item><see cref="ExhaustedCatchUps"/>: what the Worker reads when it decides whether a running workflow may be
/// given its messages.</item>
/// </list>
/// <para>
/// <see cref="Remove"/> is how the owner forgets a message: it takes the message out of what is held by id and out
/// of every group. Two other changes to what is held by id do not touch the groups: <see cref="Hold"/> over an id
/// that is already held, after which the message that was held under it can still be in a group, and
/// <see cref="Rekey"/>. <see cref="Hold"/> and <see cref="Remove"/> take the id from the delivery's message, so the
/// Worker gives the message of a held delivery another id only together with <see cref="Rekey"/>.
/// </para>
/// <para>
/// Not thread-safe and takes no lock: like every field of <c>WorkerMemory</c> it relies on the Worker.
/// </para>
/// </summary>
internal sealed class HeldDeliveries
{
    private readonly Dictionary<InboxKey, Delivery> _byId = [];
    private readonly HashSet<Delivery> _timedJobs = [];
    private readonly List<Delivery> _meets = [];
    private readonly HashSet<Delivery> _exhaustedCatchUps = [];

    /// <summary>Every message held, by its id.</summary>
    public IReadOnlyDictionary<InboxKey, Delivery> ById => _byId;

    /// <summary>
    /// Every message held. The Worker starts jobs in the order this gives them, so the order of the changes to what
    /// is held by id is part of how a worker behaves. It is the dictionary's own collection, which a loop goes
    /// through without allocating.
    /// </summary>
    public Dictionary<InboxKey, Delivery>.ValueCollection All => _byId.Values;

    /// <summary>
    /// The deliveries that joined with <see cref="AddTimedJob"/> and left with neither <see cref="RemoveTimedJob"/>
    /// nor <see cref="Remove"/>.
    /// </summary>
    public IReadOnlyCollection<Delivery> TimedJobs => _timedJobs;

    /// <summary>
    /// The tickets that joined with <see cref="AddMeet"/> and were not removed, in the order they joined, except that
    /// <see cref="RotateNextEventStep"/> moves the step it returns to the end.
    /// </summary>
    public IReadOnlyList<Delivery> Meets => _meets;

    /// <summary>The tickets that joined with <see cref="AddExhaustedCatchUp"/> and were not removed.</summary>
    public IReadOnlyCollection<Delivery> ExhaustedCatchUps => _exhaustedCatchUps;

    /// <summary>
    /// Holds <paramref name="item"/> under the id of its message. A message that was held under that id is no longer
    /// found by it, and stays in the groups it was in.
    /// </summary>
    public void Hold(Delivery item) => _byId[item.Message.InboxKey] = item;

    /// <summary>
    /// Stops holding what is held under <paramref name="from"/>, then holds <paramref name="item"/> under
    /// <paramref name="to"/>. No group changes. Throws when another message is held under <paramref name="to"/>,
    /// and then nothing is held under <paramref name="from"/> any more.
    /// </summary>
    public void Rekey(InboxKey from, InboxKey to, Delivery item)
    {
        _byId.Remove(from);
        _byId.Add(to, item);
    }

    /// <summary>
    /// Takes <paramref name="item"/> out of every group, and stops holding what is held under the id of its message,
    /// which is another delivery when one was held over that id.
    /// </summary>
    public void Remove(Delivery item)
    {
        _timedJobs.Remove(item);
        _byId.Remove(item.Message.InboxKey);
        _meets.Remove(item);
        _exhaustedCatchUps.Remove(item);
    }

    /// <summary>A job's ticket that has a deadline joins the timed jobs, once however often it is added.</summary>
    public void AddTimedJob(Delivery ticket) => _timedJobs.Add(ticket);

    /// <summary>Takes a delivery out of the timed jobs. What is held by id does not change.</summary>
    public void RemoveTimedJob(Delivery ticket) => _timedJobs.Remove(ticket);

    /// <summary>A ticket that asks the owner to read or publish events joins the event tickets, behind the others.</summary>
    public void AddMeet(Delivery ticket) => _meets.Add(ticket);

    /// <summary>Whether an event ticket matches. It is <see cref="List{T}.Exists"/>, which allocates no enumerator.</summary>
    public bool AnyMeet(Predicate<Delivery> match) => _meets.Exists(match);

    /// <summary>
    /// Returns the first event step that is not taken, or null, and moves it behind the other tickets, so the next
    /// call returns another step when there is one.
    /// </summary>
    public Delivery? RotateNextEventStep()
    {
        var step = _meets.FirstOrDefault(ticket => ticket.Message.HasFencedEventStep && !ticket.Taken);
        if (step is null) return null;
        _meets.Remove(step);
        _meets.Add(step);
        return step;
    }

    /// <summary>An event ticket joins the exhausted ones, once however often it is added.</summary>
    public void AddExhaustedCatchUp(Delivery ticket) => _exhaustedCatchUps.Add(ticket);
}
