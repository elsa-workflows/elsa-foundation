using Elsa.Workflows.Engine.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Actors;
using IActorType = Elsa.Actors.Core.IActorType;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public sealed partial class EfStore : IRootReadStore
{
    internal IWorkflowReadStore WorkflowReads => new WorkflowReadStore(create);

    internal RootReads OpenRootReads(FoundationReadCursor cursor, int pageSize) => new(this, WorkflowReads, cursor, pageSize);

    async Task<CommittedRoot?> IRootReadStore.ReadCommittedRootAsync(string tenant, string reference, CancellationToken token) =>
        await ReadFirstRootAsync(tenant, reference, token) is { } root
            ? new(root.TypeData, root.State, root.Status, root.ParkAt is not null) : null;

    Task<bool> IRootReadStore.HasCommittedRootRetirementAsync(string tenant, string reference, CancellationToken token) =>
        HasCommittedRootRetirementAsync(tenant, reference, token);
    Task<(RootListItem Item, long AsOf)?> IRootReadStore.ReadRootActorAsync(string tenant, string reference, CancellationToken token) =>
        ReadRootActorAsync(tenant, reference, token);
    Task<RootListPage> IRootReadStore.ReadRootActorListAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit, CancellationToken token) =>
        ReadRootActorListAsync(tenant, query, after, limit, token);
    Task<RootJournalPage> IRootReadStore.ReadRootJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token) =>
        ReadRootJournalAsync(tenant, reference, fromPosition, limit, token);
    Task<ActorSequencedJournalPage?> IRootReadStore.ReadRootSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit, CancellationToken token) =>
        ReadRootSequencedJournalAsync(tenant, reference, after, upper, limit, token);
    Task<RootInboxPage> IRootReadStore.ReadRootInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token) =>
        ReadRootInboxAsync(tenant, reference, after, limit, token);
    Task<ParkInboxSnapshot?> IRootReadStore.ReadRootParkInboxAsync(string tenant, string reference, FoundationParkMark mark, long afterRevision, long after, int limit, CancellationToken token) =>
        ReadRootParkInboxAsync(tenant, reference, mark, afterRevision, after, limit, token);
    Task<bool> IRootReadStore.CanRetryParkDeliveryAsync(string tenant, string reference, FoundationParkMark mark, CancellationToken token) =>
        CanRetryParkDeliveryAsync(tenant, reference, mark, token);
    Task<ActorRetentionPolicy> IRootReadStore.ReadRootRetentionPolicyAsync(BoundScope scope, string actorType, CancellationToken token) =>
        ReadRootRetentionPolicyAsync(scope, actorType, token);
    Task<ActorRetentionPolicyChange> IRootReadStore.TryApplyRootRetentionPolicyAsync(BoundScope scope, string actorType, long expectedRevision, ActorRetentionWindows proposed, long automaticNewlyEligibleLimit, string? confirmation, CancellationToken token) =>
        TryApplyRootRetentionPolicyAsync(scope, actorType, expectedRevision, proposed, automaticNewlyEligibleLimit, confirmation, token);
    Task<ActorRetentionPage> IRootReadStore.DeleteExpiredRootsAsync(BoundScope scope, string actorType, IActorType actor, int limit, ActorRetentionCursor? from, CancellationToken token) =>
        DeleteExpiredRootsAsync(scope, actorType, actor, limit, from, token);

    internal async Task<(RootListItem Item, long AsOf)?> ReadRootActorAsync(string tenant, string reference, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await new ActorListReader(snapshot, tenant).ReadAsync(reference, token) is { } item ? (item, snapshot.Now) : null;
    }

    internal async Task<RootListPage> ReadRootActorListAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await new ActorListReader(snapshot, tenant).ReadPageAsync(query, after, limit, token);
    }

    internal async Task<RootJournalPage> ReadRootJournalAsync(string tenant, string reference, long fromPosition, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fromPosition);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new JournalReader(snapshot, workflow).ReadPageAsync(fromPosition, limit, token) : new([], null, snapshot.Now);
    }

    internal async Task<ActorSequencedJournalPage?> ReadRootSequencedJournalAsync(string tenant, string reference, long after, long? upper, int limit,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(after);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 500);
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new JournalReader(snapshot, workflow).ReadEntriesAsync(after, upper, limit, token) : null;
    }

    internal async Task<RootInboxPage> ReadRootInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return new(await snapshot.FindWorkflowAsync(tenant, reference, token) is { } workflow
            ? await new InboxReader(snapshot, workflow, reference).ReadPageAsync(after, limit, token) : [], snapshot.Now);
    }

    internal async Task<ParkInboxSnapshot?> ReadRootParkInboxAsync(string tenant, string reference, FoundationParkMark mark, long afterRevision, long after,
        int limit, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        if (await snapshot.FindWorkflowAsync(tenant, reference, token) is not { ParkAt: { } at, ParkRevision: { } revision } workflow ||
            mark != new FoundationParkMark(revision, at) || afterRevision != 0 && workflow.Revision != afterRevision) return null;
        return new(await new InboxReader(snapshot, workflow, reference).ReadKeptPageAsync(after, limit, token), workflow.Revision, snapshot.Now);
    }
}
