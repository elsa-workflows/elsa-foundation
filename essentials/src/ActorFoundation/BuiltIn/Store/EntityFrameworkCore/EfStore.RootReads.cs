using Kernel.Foundation.Hosting;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore : IRootReadStore
{
    async Task<CommittedRoot?> IRootReadStore.ReadCommittedRootAsync(string tenant, string reference, CancellationToken token) =>
        await ReadFirstRootAsync(tenant, reference, token) is { } root
            ? new(root.TypeData, root.State, root.Status, root.ParkAt is not null) : null;

    Task<bool> IRootReadStore.HasCommittedRootRetirementAsync(string tenant, string reference, CancellationToken token) =>
        HasCommittedRootRetirementAsync(tenant, reference, token);
    Task<(RootListItem Item, long AsOf)?> IRootReadStore.ReadRootActorAsync(string tenant, string reference, CancellationToken token) =>
        ReadRootActorAsync(tenant, reference, token);
    Task<RootListPage> IRootReadStore.ReadRootActorListAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit, CancellationToken token) =>
        ReadRootActorListAsync(tenant, query, after, limit, token);
    Task<ActorTerminalOutput?> IRootReadStore.ReadRootTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token) =>
        ReadRootTerminalOutputAsync(tenant, reference, endedAt, includeValues, token);
    Task<RootJournalPage> IRootReadStore.ReadRootJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token) =>
        ReadRootJournalAsync(tenant, reference, fromPosition, limit, token);
    Task<ActorSequencedJournalPage?> IRootReadStore.ReadRootSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit, CancellationToken token) =>
        ReadRootSequencedJournalAsync(tenant, reference, after, upper, limit, token);
    Task<ActorPlaybackPage?> IRootReadStore.ReadRootPlaybackAsync(string tenant, string reference, ActorPlaybackQuery query, CancellationToken token) =>
        ReadRootPlaybackAsync(tenant, reference, query, token);
    Task<RootInboxPage> IRootReadStore.ReadRootInboxAsync(string tenant, string reference, long afterSeq, string afterOccurrence, int limit, CancellationToken token) =>
        ReadRootInboxAsync(tenant, reference, afterSeq, afterOccurrence, limit, token);
    Task<ParkInboxSnapshot?> IRootReadStore.ReadRootParkInboxAsync(string tenant, string reference, FoundationParkMark mark, long afterRevision, ParkPageCursor after, int limit, CancellationToken token) =>
        ReadRootParkInboxAsync(tenant, reference, mark, afterRevision, after, limit, token);
    Task<bool> IRootReadStore.CanRetryParkDeliveryAsync(string tenant, string reference, FoundationParkMark mark, CancellationToken token) =>
        CanRetryParkDeliveryAsync(tenant, reference, mark, token);
    Task<ActorRetentionQuote> IRootReadStore.ReadRootRetentionQuoteAsync(string tenant, string actorType, ActorRetentionWindows previous, ActorRetentionWindows proposed, KeyValuePair<string, string>? definitionLabel, long? asOf, CancellationToken token) =>
        ReadRootRetentionQuoteAsync(tenant, actorType, previous, proposed, definitionLabel, asOf, token);
    Task<ActorRetentionPolicy> IRootReadStore.ReadRootRetentionPolicyAsync(BoundScope scope, string actorType, CancellationToken token) =>
        ReadRootRetentionPolicyAsync(scope, actorType, token);
    Task<ActorRetentionPolicyChange> IRootReadStore.TryApplyRootRetentionPolicyAsync(BoundScope scope, string actorType, long expectedRevision, ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation, CancellationToken token) =>
        TryApplyRootRetentionPolicyAsync(scope, actorType, expectedRevision, proposed, automaticNewlyEligibleLimit, confirmation, token);
    Task<IReadOnlyList<ActorRecordedValue>> IRootReadStore.ListRecordedValuesAsync(string tenant, string reference, string activityExecution, CancellationToken token) =>
        ListRecordedValuesAsync(tenant, reference, activityExecution, token);
    Task<ActorRecordedValuePayload?> IRootReadStore.ReadRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal, string subject, string correlation, CancellationToken token) =>
        ReadRecordedValueAsync(tenant, reference, activityExecution, revision, ordinal, subject, correlation, token);
    Task<bool> IRootReadStore.EraseRecordedValueAsync(string tenant, string reference, string activityExecution, long revision, int ordinal, CancellationToken token) =>
        EraseRecordedValueAsync(tenant, reference, activityExecution, revision, ordinal, token);
    Task<int> IRootReadStore.ExpireRecordedValuesAsync(string tenant, CancellationToken token) =>
        ExpireRecordedValuesAsync(tenant, token);

    /// <summary>Opens the public reads of an installed PostgreSQL store. The trusted host supplies each bound scope.
    /// Checks use it to read a store without a Foundation.</summary>
    public async ValueTask<IActorReads> OpenPreviewRootReadsAsync(int pageSize = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfEqual(pageSize, int.MaxValue);
        if (!postgres || Engine is not null)
            throw new NotSupportedException("Generated-root preview reads require PostgreSQL.");
        await using var db = create();
        if (!db.Database.IsNpgsql())
            throw new NotSupportedException("Generated-root preview reads require PostgreSQL.");
        return new RootReads(this, await PostgresRootAdmission.OpenJournalCursorAsync(db, cancellationToken), pageSize);
    }
}
