using Elsa.Actors.Core;
using Elsa.Actors.Durable;

namespace Elsa.Actors.Admissions;

/// <summary>
/// Each read sees one snapshot. Its <c>AsOf</c> is the store clock at that moment. Reads and writes do not wait for each other.
/// A tenant sees only its own actors. Deleted actors are absent unless a method says otherwise.
/// </summary>
internal interface IActorReadStore
{
    /// <summary>An actor as its last commit left it, or null.</summary>
    Task<CommittedActorCheckpoint?> ReadCheckpointAsync(string tenant, string reference, CancellationToken token);

    /// <summary>The status of an actor, also after its deletion while the store remembers it. Null before its first turn.</summary>
    Task<ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token);

    /// <summary>The fingerprint of the start that created an actor, or null. The actor may not have run yet, or be deleted.</summary>
    Task<string?> ReadStartFingerprintAsync(string tenant, string reference, CancellationToken token);

    /// <summary>
    /// Whether an actor is deleted. The store forgets a deleted actor after a while, so the answer is also yes for a reference that it does
    /// not know. It is no for the actor of another tenant.
    /// </summary>
    Task<bool> IsDeletedAsync(string tenant, string reference, CancellationToken token);

    Task<(RootListItem Item, long AsOf)?> ReadActorAsync(string tenant, string reference, CancellationToken token);

    /// <summary>The first <paramref name="limit"/> actors that <paramref name="query"/> selects after <paramref name="after"/>, in its order.</summary>
    Task<RootListPage> ListActorsAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit, CancellationToken token);

    /// <summary>How many listed actors of <paramref name="type"/> have each value of <paramref name="label"/>, and the ones without it.</summary>
    Task<RootLabelCounts> CountByLabelAsync(string tenant, string type, string label, CancellationToken token);

    /// <summary>The first <paramref name="limit"/> commits of an actor from <paramref name="fromPosition"/>, that position included.</summary>
    Task<RootJournalPage> ReadJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token);

    /// <summary>
    /// The first <paramref name="limit"/> journal entries of an actor after <paramref name="after"/>, up to and including
    /// <paramref name="upper"/>, or up to the newest one. Null when there is no such actor.
    /// </summary>
    Task<ActorSequencedJournalPage?> ReadSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit,
        CancellationToken token);

    /// <summary>The first <paramref name="limit"/> messages after <paramref name="after"/> that an actor has not finished with.</summary>
    Task<RootInboxPage> ReadInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token);

    /// <summary>
    /// The first <paramref name="limit"/> messages after <paramref name="after"/> that a parked actor keeps, or null if it is no longer parked.
    /// </summary>
    Task<ParkInboxSnapshot?> ReadParkInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token);

    /// <summary>Whether an operator can recover the actor that parked at <paramref name="mark"/> in this way.</summary>
    Task<bool> CanRecoverAsync(string tenant, string reference, FoundationParkMark mark, RecoverMode mode, CancellationToken token);
}

internal sealed record RootListItem(string Reference, string Type, InstanceStatus Status, long? EndedAt, long? TerminalRevision,
    string TypeData, IReadOnlyDictionary<string, string> Labels, long? ParkAt, string? ParkFault)
{
    internal long? ParkRevision { get; init; }
    internal string? ParkResolution { get; init; }
    internal string? ParentReference { get; init; }
    /// <summary>The time a list sorts by. Every list read sets it, because the next page starts from it; a point read may leave it out.</summary>
    internal long SortAt { get; init; }
}
internal sealed record RootListPage(IReadOnlyList<RootListItem> Items, long AsOf);
internal sealed record RootLabelCounts(IReadOnlyDictionary<string, int> Counts, IReadOnlyList<RootListItem> Unlabelled, long AsOf);

internal sealed record RootJournalEntry(long Position, long Revision, string Entries);
internal sealed record RootJournalHead(long Revision, long Position, long? CancellationRevision, long? CancellationAt);
internal sealed record RootJournalPage(IReadOnlyList<RootJournalEntry> Rows, RootJournalHead? Head, long AsOf);

internal sealed record RootInboxEntry(long Seq, string Occurrence, string Id, string Kind, long? Due, int Attempts, long Size, ParkKeepReason? KeptBy);
internal sealed record RootInboxPage(IReadOnlyList<RootInboxEntry> Rows, long AsOf);

internal sealed record ParkInboxRow(long Sequence, string Id, long Scope, string Kind, long? Due, int Attempts, ParkKeepReason Reason);
/// <param name="Revision">Changes with whatever the parked actor keeps.</param>
internal sealed record ParkInboxSnapshot(IReadOnlyList<ParkInboxRow> Rows, FoundationParkMark Mark, long Revision, long AsOf);
