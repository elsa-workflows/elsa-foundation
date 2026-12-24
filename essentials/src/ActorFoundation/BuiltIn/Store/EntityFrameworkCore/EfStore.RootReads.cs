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
    Task<RootListPage> IRootReadStore.ReadRootActorListAsync(string tenant, string after, string? type, int? status, KeyValuePair<string, string>[] labels, long? endedBefore, bool? parked, int limit, CancellationToken token) =>
        ReadRootActorListAsync(tenant, after, type, status, labels, endedBefore, parked, limit, token);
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
    Task<IReadOnlyList<ActorAssignmentOccurrence>> IRootReadStore.ListRootAssignmentsAsync(string tenant, string reference, long afterRevision, int afterOrdinal, int limit, CancellationToken token) =>
        ListRootAssignmentsAsync(tenant, reference, afterRevision, afterOrdinal, limit, token);
    Task<ActorAssignmentPayload?> IRootReadStore.ReadRootAssignmentAsync(string tenant, string reference, long revision, int ordinal, string subject, string correlation, CancellationToken token) =>
        ReadRootAssignmentAsync(tenant, reference, revision, ordinal, subject, correlation, token);
    Task<bool> IRootReadStore.EraseRootAssignmentAsync(string tenant, string reference, long revision, int ordinal, CancellationToken token) =>
        EraseRootAssignmentAsync(tenant, reference, revision, ordinal, token);
    Task<int> IRootReadStore.ExpireRootAssignmentsAsync(string tenant, CancellationToken token) =>
        ExpireRootAssignmentsAsync(tenant, token);

    /// <summary>Opens the public reads of an installed PostgreSQL store. The trusted host supplies each bound scope.
    /// A store that no workflow host can open answers only the point, list and journal reads.</summary>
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
