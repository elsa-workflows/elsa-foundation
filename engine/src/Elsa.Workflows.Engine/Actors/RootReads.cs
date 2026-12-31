using Elsa.Actors.Admissions;
using Elsa.Actors.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// Composes actor reads and workflow projections under the caller's bound scope.
/// </summary>
internal sealed class RootReads(IReadStore store, IDeliveryStore deliveries, FoundationReadCursor cursor, int pageSize)
    : IActorReads, IActorTerminalOutputReads, IActorSequencedJournalReads, IActorPlaybackReads,
      IActorParkInboxReads, IActorRecordedValues, IActorCommittedStateReads, IActorCommittedRetirementReads,
      IActorLabelCounts, IPendingRootStartReads
{
    private readonly ActorReads _actors = store.OpenActorReads(cursor, pageSize);
    private readonly RecordedValues _recordedValues = new(store, deliveries);

    public ValueTask<bool> HasCommittedRetirementAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
        _actors.HasCommittedRetirementAsync(scope, actor, cancellationToken);

    public ValueTask<bool> CanRecoverAsync(BoundScope scope, ActorRef actor, string selection, RecoverMode mode,
        CancellationToken cancellationToken = default) =>
        _actors.CanRecoverAsync(scope, actor, selection, mode, cancellationToken);

    public ValueTask<Page<ParkInboxEntry>?> ReadParkInboxAsync(BoundScope scope, ActorRef actor, string selection,
        PageToken? from = null, CancellationToken cancellationToken = default) =>
        _actors.ReadParkInboxAsync(scope, actor, selection, from, cancellationToken);

    public ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor,
        CancellationToken cancellationToken = default) =>
        _actors.ReadCommittedStateAsync(scope, actor, cancellationToken);

    public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
        _actors.GetAsync(scope, actor, cancellationToken);

    public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null,
        CancellationToken cancellationToken = default) =>
        _actors.ListAsync(scope, query, from, cancellationToken);

    public ValueTask<ActorLabelCounts> CountByLabelAsync(BoundScope scope, string type, string label, CancellationToken cancellationToken = default) =>
        _actors.CountByLabelAsync(scope, type, label, cancellationToken);

    public ValueTask<ActorSequencedJournalPage?> ReadSequencedJournalAsync(BoundScope scope, ActorRef actor,
        long afterSequence, long? upperSequence, int limit, CancellationToken cancellationToken = default) =>
        _actors.ReadSequencedJournalAsync(scope, actor, afterSequence, upperSequence, limit, cancellationToken);

    public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default) =>
        _actors.TailAsync(scope, actor, from, cancellationToken);

    public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default) =>
        _actors.InboxAsync(scope, actor, from, cancellationToken);

    public ValueTask<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(BoundScope scope, string? after, int limit, CancellationToken token) =>
        new(store.ReadPendingStartsAsync(scope.Tenant, after, limit, token));

    public async ValueTask<ActorTerminalOutput?> ReadTerminalOutputAsync(BoundScope scope, ActorRef actor, long endedAt,
        bool includeValues, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!FoundationRootCreator.IsGeneratedReference(actor.Id)) return null;
        return await store.ReadTerminalOutputAsync(scope.Tenant, actor.Id, endedAt, includeValues, cancellationToken);
    }

    public ValueTask<IReadOnlyList<ActorRecordedValue>> ListRecordedValuesAsync(BoundScope scope, ActorRef actor, string activityExecution,
        CancellationToken token = default) => _recordedValues.ListRecordedValuesAsync(scope, actor, activityExecution, token);

    public ValueTask<ActorRecordedValuePayload?> ReadRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision,
        int ordinal, string subject, string correlation, CancellationToken token = default) =>
        _recordedValues.ReadRecordedValueAsync(scope, actor, activityExecution, revision, ordinal, subject, correlation, token);

    public ValueTask<bool> EraseRecordedValueAsync(BoundScope scope, ActorRef actor, string activityExecution, long revision, int ordinal,
        CancellationToken token = default) => _recordedValues.EraseRecordedValueAsync(scope, actor, activityExecution, revision, ordinal, token);

    public ValueTask<int> ExpireRecordedValuesAsync(BoundScope scope, CancellationToken token = default) =>
        _recordedValues.ExpireRecordedValuesAsync(scope, token);

    public async ValueTask<ActorPlaybackPage?> ReadPlaybackAsync(BoundScope scope, ActorRef actor, ActorPlaybackQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, 100);
        if (query.Position < 0 || query.UpperSequence < 0 || query.RetainedAfterSequence < 0) throw new ArgumentOutOfRangeException(nameof(query));
        if (query.IncludeDescendants && query.Activity is null)
            throw new ArgumentException("Descendant playback requires an exact activity scope.", nameof(query));
        return FoundationRootCreator.IsGeneratedReference(actor.Id)
            ? await store.ReadPlaybackAsync(scope.Tenant, actor.Id, query, cancellationToken) : null;
    }
}
