using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// The part of an engine store that shows workflows to hosts and operators. <see cref="RootReads"/> and <see cref="RecordedValues"/> hold the
/// rules. Each read sees one moment of the store, and its <c>AsOf</c> is the store's clock at that moment. It neither waits for work that writes
/// nor makes that wait. A tenant sees only its own workflows, and a deleted workflow is gone unless a method says otherwise.
/// </summary>
internal interface IReadStore
{
    /// <summary>A workflow as its last commit left it, or null.</summary>
    Task<CommittedActorCheckpoint?> ReadCheckpointAsync(string tenant, string reference, CancellationToken token);

    /// <summary>The status of a workflow, also after its deletion while the store remembers it. Null before its first turn.</summary>
    Task<ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token);

    /// <summary>The fingerprint of the start that created a workflow, or null. The workflow may not have run yet, or be deleted.</summary>
    Task<string?> ReadStartFingerprintAsync(string tenant, string reference, CancellationToken token);

    /// <summary>
    /// Whether a workflow is deleted. The store forgets a deleted workflow after a while, so the answer is also yes for a reference that it does
    /// not know. It is no for the workflow of another tenant.
    /// </summary>
    Task<bool> IsDeletedAsync(string tenant, string reference, CancellationToken token);

    Task<(RootListItem Item, long AsOf)?> ReadActorAsync(string tenant, string reference, CancellationToken token);

    /// <summary>The first <paramref name="limit"/> workflows that <paramref name="query"/> selects after <paramref name="after"/>, in its order.</summary>
    Task<RootListPage> ListActorsAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit, CancellationToken token);

    /// <summary>
    /// The first <paramref name="limit"/> workflows after the reference <paramref name="after"/>, in the order of the references, whose start was
    /// accepted and whose first turn has not committed.
    /// </summary>
    Task<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(string tenant, string? after, int limit, CancellationToken token);

    /// <summary>The first <paramref name="limit"/> commits of a workflow from <paramref name="fromPosition"/>, that position included.</summary>
    Task<RootJournalPage> ReadJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token);

    /// <summary>
    /// The first <paramref name="limit"/> journal entries of a workflow after <paramref name="after"/>, up to and including
    /// <paramref name="upper"/>, or up to the newest one. Null when there is no such workflow.
    /// </summary>
    Task<ActorSequencedJournalPage?> ReadSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit,
        CancellationToken token);

    /// <summary>The first <paramref name="limit"/> messages after <paramref name="after"/> that a workflow has not finished with.</summary>
    Task<RootInboxPage> ReadInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token);

    /// <summary>
    /// The first <paramref name="limit"/> messages after <paramref name="after"/> that a parked workflow keeps, or null when the workflow is not
    /// parked.
    /// </summary>
    Task<ParkInboxSnapshot?> ReadParkInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token);

    /// <summary>Whether an operator can recover the workflow that parked at <paramref name="mark"/> in this way.</summary>
    Task<bool> CanRecoverAsync(string tenant, string reference, FoundationParkMark mark, RecoverMode mode, CancellationToken token);

    /// <summary>The output of a workflow that ended at <paramref name="endedAt"/>, or null.</summary>
    /// <param name="includeValues">Whether to read the values too. They can be large.</param>
    Task<ActorTerminalOutput?> ReadTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token);

    /// <summary>What the activities of a workflow did, or null when there is no such workflow.</summary>
    Task<ActorPlaybackPage?> ReadPlaybackAsync(string tenant, string reference, ActorPlaybackQuery query, CancellationToken token);

    /// <summary>The values that one activity execution recorded, in the order in which the workflow wrote them.</summary>
    Task<RecordedValueList> ListRecordedValuesAsync(string tenant, string reference, string activityExecution, CancellationToken token);
}

/// <summary>What an activity execution recorded, with the time after which each payload may not be read any more.</summary>
internal sealed record RecordedValueList(IReadOnlyList<(ActorRecordedValue Value, long? ExpiresAt)> Rows, long AsOf);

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

internal sealed record RootJournalEntry(long Position, long Revision, string Entries);
internal sealed record RootJournalHead(long Revision, long Position, long? CancellationRevision, long? CancellationAt);
internal sealed record RootJournalPage(IReadOnlyList<RootJournalEntry> Rows, RootJournalHead? Head, long AsOf);

internal sealed record RootInboxEntry(long Seq, string Occurrence, string Id, string Kind, long? Due, int Attempts, long Size, ParkKeepReason? KeptBy);
internal sealed record RootInboxPage(IReadOnlyList<RootInboxEntry> Rows, long AsOf);

internal sealed record ParkInboxRow(long Sequence, string Id, long Scope, string Kind, long? Due, int Attempts, ParkKeepReason Reason);
/// <param name="Revision">Changes with whatever the parked workflow keeps.</param>
internal sealed record ParkInboxSnapshot(IReadOnlyList<ParkInboxRow> Rows, FoundationParkMark Mark, long Revision, long AsOf);
