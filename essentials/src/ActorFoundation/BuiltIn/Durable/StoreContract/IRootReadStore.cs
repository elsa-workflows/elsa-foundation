using Kernel.Durable;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Hosting;

/// <summary>
/// What <see cref="RootReads"/> asks of a store. Each read is one consistent snapshot, and its <c>AsOf</c> is the store's clock in that
/// snapshot. A tenant's reads see only that tenant's actors. An empty reference matches no actor. The retention policy and the captured
/// assignments also have their own writes here, which no actor's owner takes part in.
/// </summary>
internal interface IRootReadStore
{
    Task<CommittedRoot?> ReadCommittedRootAsync(string tenant, string reference, CancellationToken token);
    Task<bool> HasCommittedRootRetirementAsync(string tenant, string reference, CancellationToken token);

    Task<(RootListItem Item, long AsOf)?> ReadRootActorAsync(string tenant, string reference, CancellationToken token);

    /// <summary>The actors the query selects, in its order, after <paramref name="after"/>.</summary>
    Task<RootListPage> ReadRootActorListAsync(string tenant, Contract.ActorQuery query, ActorListBookmark after, int limit, CancellationToken token);

    Task<Contract.ActorTerminalOutput?> ReadRootTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token);

    /// <summary>Commits from <paramref name="fromPosition"/>, that position included.</summary>
    Task<RootJournalPage> ReadRootJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token);

    Task<Contract.ActorSequencedJournalPage?> ReadRootSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit,
        CancellationToken token);
    Task<Contract.ActorPlaybackPage?> ReadRootPlaybackAsync(string tenant, string reference, Contract.ActorPlaybackQuery query, CancellationToken token);

    Task<RootInboxPage> ReadRootInboxAsync(string tenant, string reference, long afterSeq, string afterOccurrence, int limit, CancellationToken token);

    /// <summary>The deliveries that a Park keeps. Null when the actor left <paramref name="mark"/> or its Park changed after <paramref name="afterRevision"/>.</summary>
    Task<ParkInboxSnapshot?> ReadRootParkInboxAsync(string tenant, string reference, FoundationParkMark mark, long afterRevision, ParkPageCursor after,
        int limit, CancellationToken token);
    Task<bool> CanRetryParkDeliveryAsync(string tenant, string reference, FoundationParkMark mark, CancellationToken token);

    Task<Contract.ActorRetentionQuote> ReadRootRetentionQuoteAsync(string tenant, string actorType, Contract.ActorRetentionWindows previous,
        Contract.ActorRetentionWindows proposed, KeyValuePair<string, string>? definitionLabel, long? asOf, CancellationToken token);
    Task<Contract.ActorRetentionPolicy> ReadRootRetentionPolicyAsync(Contract.BoundScope scope, string actorType, CancellationToken token);
    Task<Contract.ActorRetentionPolicyChange> TryApplyRootRetentionPolicyAsync(Contract.BoundScope scope, string actorType, long expectedRevision,
        Contract.ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation, CancellationToken token);
    Task<Contract.ActorRetentionPage> DeleteExpiredRootsAsync(Contract.BoundScope scope, string actorType, Contract.IActorType actor, int limit,
        Contract.ActorRetentionCursor? from, CancellationToken token);

    /// <summary>The values one activity execution recorded, in the order the actor wrote them.</summary>
    Task<IReadOnlyList<Contract.ActorRecordedValue>> ListRecordedValuesAsync(string tenant, string reference, string activityExecution,
        CancellationToken token);
    Task<Contract.ActorRecordedValuePayload?> ReadRecordedValueAsync(string tenant, string reference, string activityExecution, long revision,
        int ordinal, string subject, string correlation, CancellationToken token);
    Task<bool> EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal, CancellationToken token);
    Task<int> ExpireRecordedValuesAsync(string tenant, CancellationToken token);
}

/// <summary>An actor's state as its last commit left it.</summary>
internal sealed record CommittedRoot(string TypeData, string? State, InstanceStatus Status, bool Parked);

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
internal sealed record ParkInboxSnapshot(IReadOnlyList<ParkInboxRow> Rows, long Revision, long AsOf);
