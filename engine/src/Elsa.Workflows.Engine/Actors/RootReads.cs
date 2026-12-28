using System.Buffers.Binary;
using System.Text;
using Elsa.Actors.Core;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Durable;
using Bookmark = Elsa.Workflows.Engine.Durable.FoundationJournalPaging.Bookmark;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// Composes actor reads and workflow projections under the caller's bound scope.
/// </summary>
internal sealed class RootReads(IReadStore store, IDeliveryStore deliveries, FoundationReadCursor cursor, int pageSize)
    : IActorReads, IActorTerminalOutputReads, IActorSequencedJournalReads, IActorPlaybackReads,
      IActorParkInboxReads, IActorRecordedValues, IActorCommittedStateReads, IActorCommittedRetirementReads,
      IPendingRootStartReads
{
    private const int MaxParkInboxCursorBytes = 1024;
    private readonly int _pageSize = pageSize is > 0 and < int.MaxValue
        ? pageSize : throw new ArgumentOutOfRangeException(nameof(pageSize));
    private readonly RecordedValues _recordedValues = new(store, deliveries);

    public ValueTask<bool> HasCommittedRetirementAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.IsHostIsolated || !FoundationRootCreator.IsGeneratedReference(actor.Id)) return ValueTask.FromResult(false);
        return new(store.IsDeletedAsync(scope.Tenant, actor.Id, cancellationToken));
    }

    private sealed record ParkInboxBookmark(FoundationParkMark Mark, long Revision, long After);

    public async ValueTask<bool> CanRecoverAsync(BoundScope scope, ActorRef actor, string selection, RecoverMode mode,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        return !scope.IsHostIsolated && FoundationRootCreator.IsGeneratedReference(actor.Id) &&
            RootSelection.OpenPark(cursor, selection, scope.Tenant, actor.Id) is { Revision: > 0, At: > 0 } mark &&
            await store.CanRecoverAsync(scope.Tenant, actor.Id, mark, mode, cancellationToken);
    }

    public async ValueTask<Page<ParkInboxEntry>?> ReadParkInboxAsync(BoundScope scope, ActorRef actor, string selection,
        PageToken? from = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!FoundationRootCreator.IsGeneratedReference(actor.Id) ||
            RootSelection.OpenPark(cursor, selection, scope.Tenant, actor.Id) is not { Revision: > 0, At: > 0 } mark)
            return null;

        var context = Encoding.UTF8.GetBytes(DurableKeyJson.Write(new { Read = "root-park-inbox/1", scope.Tenant, Actor = actor.Id }));
        var after = 0L;
        var revision = 0L;
        if (from is { } continuation)
        {
            var bookmark = OpenParkInboxBookmark(context, continuation.Value);
            if (bookmark.Mark != mark || bookmark.Revision <= 0) return null;
            revision = bookmark.Revision;
            after = bookmark.After;
        }

        var snapshot = await store.ReadParkInboxAsync(scope.Tenant, actor.Id, after, _pageSize + 1, cancellationToken);
        if (snapshot is null || snapshot.Mark != mark || from is not null && snapshot.Revision != revision) return null;
        var rows = snapshot.Rows;
        var page = rows.Take(_pageSize).Select(row => new ParkInboxEntry(
            cursor.InboxHandle(DurableKeyJson.Write(new { scope.Tenant, Actor = actor.Id, mark, row.Sequence, row.Id, row.Scope })),
            row.Kind, row.Reason == ParkKeepReason.Consumed ? DeliveryState.Consumed : DeliveryState.Arrived,
            row.Due, row.Attempts)).ToArray();

        PageToken? next = null;
        if (rows.Count > _pageSize)
        {
            var last = rows[_pageSize - 1];
            var bookmark = new ParkInboxBookmark(mark, snapshot.Revision, last.Sequence);
            next = new(cursor.Seal(context, Encoding.UTF8.GetBytes(DurableKeyJson.Write(bookmark))));
        }
        return new(page, next, snapshot.AsOf);
    }

    private ParkInboxBookmark OpenParkInboxBookmark(ReadOnlySpan<byte> context, string? token)
    {
        if (string.IsNullOrEmpty(token)) throw InvalidParkInboxCursor();
        var padding = token.EndsWith("==", StringComparison.Ordinal) ? 2 : token.EndsWith('=') ? 1 : 0;
        var length = token.Length / 4 * 3 - padding - FoundationReadCursor.Overhead;
        if (token.Length % 4 != 0 || length is <= 0 or > MaxParkInboxCursorBytes)
            throw InvalidParkInboxCursor();
        Span<byte> plain = stackalloc byte[length];
        if (!cursor.TryOpen(context, token, plain)) throw InvalidParkInboxCursor();
        return DurableKeyJson.Read<ParkInboxBookmark>(Encoding.UTF8.GetString(plain));
    }

    private static ArgumentException InvalidParkInboxCursor() => new("The continuation does not match this actor Park inbox.", "from");

    public async ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return FoundationRootCreator.IsGeneratedReference(actor.Id) ? await store.ReadCheckpointAsync(scope.Tenant, actor.Id, cancellationToken) : null;
    }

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

    public async ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (!FoundationRootCreator.IsGeneratedReference(actor.Id)) return null;
        var read = await store.ReadActorAsync(scope.Tenant, actor.Id, cancellationToken);
        return read is { } found ? View(scope, found.Item, found.AsOf) : null;
    }

    public async ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();
        var labels = query.Labels?.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray() ?? [];
        var context = Encoding.UTF8.GetBytes(DurableKeyJson.Write(new
        {
            Read = "root-actor-list/1", scope.Tenant, query.Type, query.Status, Labels = labels, query.From, query.To, query.Parked, query.Order
        }));
        var after = default(ActorListBookmark);
        if (from is { } token && !cursor.TryOpenActorList(context, token.Value, out after))
            throw new ArgumentException("The continuation does not match this actor list.", nameof(from));
        var page = await store.ListActorsAsync(scope.Tenant, query, after, _pageSize + 1, cancellationToken);
        var items = page.Items.Take(_pageSize).Select(row => View(scope, row, page.AsOf) with
        {
            Continuation = new(cursor.SealActorList(context, new(row.SortAt, row.Reference))),
            ListedAt = row.SortAt
        }).ToArray();
        return new(items, page.Items.Count > _pageSize ? items[^1].Continuation : null, page.AsOf);
    }

    private ActorView View(BoundScope scope, RootListItem row, long asOf)
    {
        var header = new ActorHeader(new(row.Reference), row.Type, scope.Tenant, (ActorStatus)row.Status, row.ParkFault,
            row.ParentReference is { } parent ? new ActorRef(parent) : null, row.EndedAt, row.TypeData, row.Labels);
        var selection = row switch
        {
            { Status: InstanceStatus.Running } =>
                RootSelection.SealRunning(cursor, scope.Tenant, row.Reference),
            { TerminalRevision: > 0 and var revision, EndedAt: { } at } =>
                RootSelection.SealTerminal(cursor, scope.Tenant, row.Reference, revision, at),
            { ParkAt: { } parkedAt, ParkRevision: { } parkRevision } =>
                RootSelection.SealPark(cursor, scope.Tenant, row.Reference, parkRevision, parkedAt),
            _ => null
        };
        return new(header, selection, row.ParkAt is { } parkAt ? new(parkAt, row.ParkResolution) : null, asOf);
    }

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

    public async ValueTask<ActorSequencedJournalPage?> ReadSequencedJournalAsync(BoundScope scope, ActorRef actor,
        long afterSequence, long? upperSequence, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentOutOfRangeException.ThrowIfNegative(afterSequence);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, 500);
        return FoundationRootCreator.IsGeneratedReference(actor.Id)
            ? await store.ReadSequencedJournalAsync(scope.Tenant, actor.Id, afterSequence, upperSequence, limit, cancellationToken) : null;
    }

    public async ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var context = FoundationJournalPaging.Context(scope.Tenant, actor.Id);
        Span<byte> bookmark = stackalloc byte[Bookmark.Size];
        if (from is { } token && !cursor.TryOpen(context, token.Value, bookmark))
            throw new ArgumentException("The continuation does not match this actor journal.", nameof(from));
        var after = from is null ? default : Bookmark.Read(bookmark);

        // Issued root references are ASCII hex. An unissued, unrepresentable reference is a
        // normal miss, and an empty read still carries the database clock.
        var reference = FoundationRootCreator.IsGeneratedReference(actor.Id) ? actor.Id : "";
        var snapshot = await store.ReadJournalAsync(scope.Tenant, reference, after.Position, _pageSize + 1, cancellationToken);
        var (entries, last) = FoundationJournalPaging.Read(
            snapshot.Rows.Select(row => (row.Position, row.Revision, row.Entries)), after, _pageSize);

        PageToken? next = entries.Count > 0 ? Seal(last) : null;
        var head = snapshot.Head;
        return new(entries, next, snapshot.AsOf)
        {
            JournalHeadRevision = head?.Revision,
            JournalCatchUpToken = head is null ? null : Seal(Bookmark.AfterPosition(head.Position)),
            JournalCancellation = head is { CancellationRevision: > 0 and var revision, CancellationAt: { } at }
                ? new JournalCancellation(revision, at)
                : null
        };

        PageToken Seal(Bookmark mark)
        {
            Span<byte> landing = stackalloc byte[Bookmark.Size];
            mark.Write(landing);
            return new(cursor.Seal(context, landing));
        }
    }

    public async ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var context = Encoding.UTF8.GetBytes(DurableKeyJson.Write(new { Read = "root-inbox/1", scope.Tenant, Actor = actor.Id }));
        var bookmark = new byte[sizeof(long)];
        if (from is { } token && !cursor.TryOpen(context, token.Value, bookmark))
            throw new ArgumentException("The continuation does not match this actor inbox.", nameof(from));
        var after = BinaryPrimitives.ReadInt64LittleEndian(bookmark);
        var reference = FoundationRootCreator.IsGeneratedReference(actor.Id) ? actor.Id : "";
        var snapshot = await store.ReadInboxAsync(scope.Tenant, reference, after, _pageSize + 1, cancellationToken);
        var page = snapshot.Rows.Take(_pageSize).Select(row => new DeliveryView(
            cursor.InboxHandle(DurableKeyJson.Write(new { scope.Tenant, Reference = reference, row.Occurrence, row.Seq })),
            row.Id, row.Kind, null, row.Due, row.KeptBy switch
            {
                ParkKeepReason.Consumed => DeliveryState.Consumed,
                ParkKeepReason.Arrived => DeliveryState.Arrived,
                null => DeliveryState.Pending,
                _ => throw new StoreFormatException("The root inbox has an unsupported kept reason.")
            }, row.Attempts, row.Size)).ToArray();
        PageToken? next = null;
        if (snapshot.Rows.Count > _pageSize)
        {
            BinaryPrimitives.WriteInt64LittleEndian(bookmark, snapshot.Rows[_pageSize - 1].Seq);
            next = new(cursor.Seal(context, bookmark));
        }
        return new(page, next, snapshot.AsOf);
    }
}
