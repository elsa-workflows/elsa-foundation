using System.Text.Json.Serialization;

namespace Elsa.Actors.Core;

/// <summary>An opaque continuation for a read.</summary>
public readonly record struct PageToken(string Value);

public sealed record Page<T>(IReadOnlyList<T> Items, PageToken? Next, long AsOf)
{
    /// <summary>The actor's committed revision in this journal snapshot, including an empty page for a live actor.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? JournalHeadRevision { get; init; }

    /// <summary>An opaque bookmark beyond the journal commits visible in this snapshot. Use it to read later commits.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PageToken? JournalCatchUpToken { get; init; }

    /// <summary>The actor's committed cancellation in the same journal snapshot, when retained.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JournalCancellation? JournalCancellation { get; init; }
}

public sealed record ActorView(ActorHeader Header, string? Selection, ParkView? Park, long AsOf)
{
    /// <summary>In a list, the continuation that starts after this actor.</summary>
    [JsonIgnore]
    public PageToken? Continuation { get; init; }

    /// <summary>In a list, the time the list keeps for this actor (<see cref="ActorQuery"/>), so that a reader can merge two lists.</summary>
    [JsonIgnore]
    public long? ListedAt { get; init; }
}

/// <summary>
/// The filters and order of an actor list. The list keeps one time for each actor, in Unix milliseconds: when it ended, or,
/// while it runs, when the list first saw it. <paramref name="From"/> and <paramref name="To"/> are inclusive bounds on that time.
/// </summary>
public sealed record ActorQuery(
    string? Type = null,
    ActorStatus? Status = null,
    IReadOnlyDictionary<string, string>? Labels = null,
    long? From = null,
    long? To = null,
    bool? Parked = null,
    ActorListOrder Order = ActorListOrder.Reference);

public enum ActorListOrder
{
    /// <summary>By reference. An actor keeps its place, so a reader that follows every page sees each actor that stays listed.</summary>
    Reference,
    OldestFirst,
    NewestFirst
}

public sealed record ParkView(long At, string? OpenResolution);

public sealed record JournalEntry(long Revision, string Entry)
{
    /// <summary>The zero-based entry order within the committed revision, when exposed by the reader.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CommitOrdinal { get; init; }

    // Readers may omit the ordinal. Preserve equality for callers comparing journal contents.
    public bool Equals(JournalEntry? other) => other is not null && Revision == other.Revision && Entry == other.Entry;

    public override int GetHashCode() => HashCode.Combine(Revision, Entry);
}

public sealed record JournalCancellation(long Revision, long At);

public enum DeliveryState { Pending, Held, Consumed, Arrived }

public sealed record DeliveryView(
    string Handle,
    string Id,
    string Kind,
    ActorRef? Sender,
    long? Due,
    DeliveryState State,
    int Attempts,
    long Size);

public interface IActorReads
{
    ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default);

    ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null,
        CancellationToken cancellationToken = default);

    /// <summary>A nonempty page returns a bookmark after its last entry, including when the reader catches up.</summary>
    ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default);

    ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Reads kept delivery metadata for a single committed Park mark, under the host's bound tenant.</summary>
public interface IActorParkInboxReads
{
    /// <summary>
    /// Whether the selected Park can be recovered in this mode. A Retry needs one failed delivery that can be delivered again. A Resume needs a
    /// committed state to go on from. Neither is possible once more has arrived than one recovery can deliver. False for every other mode.
    /// The actor can still refuse the command, when it can't restore what it waited for.
    /// </summary>
    ValueTask<bool> CanRecoverAsync(BoundScope scope, ActorRef actor, string selection, RecoverMode mode,
        CancellationToken cancellationToken = default);

    /// <summary>Returns null if the selected mark changed or the Park advanced since the preceding page.</summary>
    ValueTask<Page<ParkInboxEntry>?> ReadParkInboxAsync(BoundScope scope, ActorRef actor, string selection,
        PageToken? from = null, CancellationToken cancellationToken = default);
}

/// <summary>Metadata for one delivery kept by the selected Park.</summary>
public sealed record ParkInboxEntry(string Handle, string Kind, DeliveryState State, long? Due, int Attempts);

/// <summary>
/// Optional read of an actor's committed state, under the host's bound scope, for the actor type that owns the state to
/// project for inspection (spec 1266). It answers the state of the last commit, never an uncommitted one. An isolated
/// scope reads only an isolated root; an ordinary scope reads only an ordinary root. Null denotes a missing,
/// retired or unreadable actor.
/// </summary>
public interface IActorCommittedStateReads
{
    ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor,
        CancellationToken cancellationToken = default);
}

/// <summary>Optional proof that an actor that once existed in the bound scope was deleted.</summary>
public interface IActorCommittedRetirementReads
{
    /// <summary>
    /// True once the actor's deletion is committed, also after its last rows are gone. An actor that never existed reads the same,
    /// so ask only about one that did.
    /// </summary>
    ValueTask<bool> HasCommittedRetirementAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default);
}

/// <summary>Optional count of a tenant's actors by the value of one label, without reading each actor.</summary>
public interface IActorLabelCounts
{
    /// <summary>
    /// Counts the listed actors of <paramref name="type"/> for each value of <paramref name="label"/>, under the host's bound scope.
    /// Meant for names and values that are plain text: one with a NUL or an unpaired surrogate may be counted in its stored form.
    /// </summary>
    ValueTask<ActorLabelCounts> CountByLabelAsync(BoundScope scope, string type, string label, CancellationToken cancellationToken = default);
}

/// <param name="Counts">The number of actors for each value of the label.</param>
/// <param name="Unlabelled">The actors without the label, such as one whose first turn could not be committed.</param>
public sealed record ActorLabelCounts(IReadOnlyDictionary<string, int> Counts, IReadOnlyList<ActorView> Unlabelled);

/// <summary>Optional bounded access to the retained, actor-local sequence of committed journal entries.</summary>
public interface IActorSequencedJournalReads
{
    /// <summary>
    /// Reads after a sequence through an optional frozen upper sequence. Null denotes a missing actor.
    /// The reader samples the retained page and sequence bounds in one snapshot.
    /// </summary>
    ValueTask<ActorSequencedJournalPage?> ReadSequencedJournalAsync(BoundScope scope, ActorRef actor, long afterSequence,
        long? upperSequence, int limit, CancellationToken cancellationToken = default);
}

/// <summary>An actor-local position. A null entry marks a retained position whose content is unavailable.</summary>
public sealed record SequencedJournalEntry(long Sequence, long Revision, int CommitOrdinal, string? Entry, long RecordedAt);

/// <summary>
/// One bounded page. Sequences, including the frozen upper bound, belong only to this actor.
/// Times are Unix milliseconds. An empty sequence has a zero retained lower bound.
/// </summary>
public sealed record ActorSequencedJournalPage(IReadOnlyList<SequencedJournalEntry> Items, long RetainedFromSequence,
    long UpperSequence, long ScannedThroughSequence, long AsOf);
