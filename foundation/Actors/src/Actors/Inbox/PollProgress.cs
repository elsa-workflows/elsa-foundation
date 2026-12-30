using Elsa.Actors.Durable;
using Elsa.Actors.Partitions;
using Elsa.Actors.Storage;

namespace Elsa.Actors.Inbox;

/// <summary>
/// How far an owner is with polling the messages of its partitions, for one period of ownership. It keeps two rules.
/// <para>
/// A message is held at most once (finding F5). A poll takes time, and what it returns is as old as its start. A row
/// whose message the owner consumed or dropped meanwhile, or that a commit rewrote or deleted meanwhile, must not be
/// held when the poll brings it. Neither must any row of a workflow for which a commit changed which of its rows may
/// be held. So while a poll is in flight the owner notes both here, and the notes stay until the next poll begins.
/// Every message the owner is about to hold is checked against the noted rows, and the poll's rows also against the
/// noted workflows.
/// </para>
/// <para>
/// A message for one of the owner's own partitions is handed over in memory only once the owner has caught up
/// (finding F1): otherwise it would overtake older rows that the owner has not polled yet. A poll shows that the
/// owner has caught up when it came back short of its limit, every row the owner expected has come back, and it
/// polled every partition the owner holds. A row that only a poll can bring makes the owner fall behind again.
/// </para>
/// It is not thread-safe and takes no lock: like every field of <see cref="WorkerMemory"/> it relies on the Worker
/// for that, and losing ownership replaces it with the memory.
/// </summary>
internal sealed class PollProgress(Flaw flaws)
{
    private readonly HashSet<InboxKey> _outdatedRows = [];
    private readonly HashSet<string> _outdatedWorkflows = new(StringComparer.Ordinal);
    private readonly Dictionary<InboxKey, int> _expected = [];   // with the partition each row is in

    /// <summary>Whether a poll is in flight.</summary>
    public bool InFlight { get; private set; }

    /// <summary>Whether the owner may hand a message for one of its own partitions over in memory.</summary>
    public bool CaughtUp { get; private set; }

    /// <summary>A poll begins. The notes for the poll before it have done their work.</summary>
    public void Begin()
    {
        InFlight = true;
        _outdatedRows.Clear();
        _outdatedWorkflows.Clear();
    }

    /// <summary>The poll came back or failed.</summary>
    public void End() => InFlight = false;

    /// <summary>
    /// The owner consumed or dropped its copy of a message that has a row, or a commit rewrote or deleted the row of
    /// a message the owner does not hold. What the poll in flight may bring for it was read before that, so it is
    /// not held.
    /// </summary>
    public void NoteOutdated(InboxKey key)
    {
        if (Notes) _outdatedRows.Add(key);
    }

    /// <summary>Whether what the last poll may have brought for this message was read before the message was consumed, dropped, rewritten or deleted.</summary>
    public bool IsOutdated(InboxKey key) => _outdatedRows.Contains(key);

    /// <summary>
    /// A commit changed which rows of a workflow may be held, or settled them. What the poll in flight has for that
    /// workflow was read before the commit, so none of it is held; a later poll brings what still counts.
    /// </summary>
    public void NoteOutdatedRowsOf(string workflow)
    {
        if (Notes) _outdatedWorkflows.Add(workflow);
    }

    /// <summary>Whether the rows that the last poll has for a workflow were read before a commit that made them out of date.</summary>
    public bool HasOutdatedRowsOf(string workflow) => _outdatedWorkflows.Contains(workflow);

    /// <summary>
    /// The owner wrote a row into one of its own partitions that was not handed over in memory. Until a poll has
    /// brought it, a short poll does not show that the owner has caught up.
    /// </summary>
    public void Expect(InboxKey key, int partition) => _expected[key] = partition;

    /// <summary>An expected row came back with a poll, or its message is gone.</summary>
    public void StopExpecting(InboxKey key) => _expected.Remove(key);

    /// <summary>The owner gave partitions up. It does not poll them any more, so their rows must not keep it from catching up.</summary>
    public void StopExpectingFrom(IReadOnlySet<int> partitions)
    {
        foreach (var key in _expected.Where(row => partitions.Contains(row.Value)).Select(row => row.Key).ToList()) _expected.Remove(key);
    }

    /// <summary>
    /// Whether a poll that brought this many rows left nothing unread in the partitions it polled: it came back short
    /// of its limit, and every row the owner expected has come back.
    /// </summary>
    public bool LeftNothingUnread(int rows, int limit) => rows < limit && _expected.Count == 0;

    /// <summary>
    /// A poll left nothing unread and polled every partition the owner holds. The Worker compares the partitions,
    /// because it holds them, and only when <see cref="LeftNothingUnread"/> says yes.
    /// </summary>
    public void CatchUp() => CaughtUp = true;

    /// <summary>The partitions have, or may have, a row that the owner has not polled.</summary>
    public void FallBehind() => CaughtUp = false;

    // MUTATION PollRace: nothing is noted while a poll is in flight.
    private bool Notes => InFlight && !Has(Flaw.PollRace);

    private bool Has(Flaw flaw) => (flaws & flaw) != 0;
}
