using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;
using Durable = Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Persistence.InMemory.Testing;

/// <summary>The point and list read routes over committed in-memory actor checkpoints.</summary>
internal sealed class ActorList : IActorReads
{
    private readonly Elsa.Workflows.Engine.Durable.InMemoryStore _store;
    private readonly int _pageSize;

    public ActorList(Elsa.Workflows.Engine.Durable.InMemoryStore store, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pageSize, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pageSize, int.MaxValue - 1);
        (_store, _pageSize) = (store, pageSize);
    }

    public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var checkpoint = _store.ReadFoundationActor(scope.Tenant, actor.Id);
        return new(checkpoint.Actor is { } found ? View(scope.Tenant, found, checkpoint.AsOf) : null);
    }

    public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        // Labels are a set of filters. Equivalent label orderings use the same continuation context.
        var labels = query.Labels?.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray() ?? [];
        var context = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Read = "actor-list",
            scope.Tenant,
            query.Type,
            query.Status,
            Labels = labels,
            query.From,
            query.To,
            query.Parked,
            query.Order
        });
        var after = default(Elsa.Workflows.Engine.Durable.ActorListBookmark);
        if (from is { } token && !_store.TryOpenActorListCursor(context, token.Value, out after))
            throw new ArgumentException("The continuation does not match this actor list.", nameof(from));

        var snapshot = _store.ReadFoundationActors(scope.Tenant);
        var order = Comparer<Elsa.Workflows.Engine.Durable.ActorListBookmark>.Create((left, right) =>
        {
            var time = query.Order == ActorListOrder.Reference ? 0 : left.SortAt.CompareTo(right.SortAt);
            var ascending = time != 0 ? time : StringComparer.Ordinal.Compare(left.Reference, right.Reference);
            return query.Order == ActorListOrder.NewestFirst ? -ascending : ascending;
        });
        var page = snapshot.Actors
            .Where(actor => Matches(actor, query, labels))
            .Select(actor => (Actor: actor, Place: new Elsa.Workflows.Engine.Durable.ActorListBookmark(SortAt(actor), actor.Reference)))
            .Where(row => after.Reference is null || order.Compare(row.Place, after) > 0)
            .OrderBy(row => row.Place, order)
            .Take(_pageSize + 1)
            .Select(row => View(scope.Tenant, row.Actor, snapshot.AsOf) with { Continuation = new(_store.SealActorListCursor(context, row.Place)) })
            .ToList();
        PageToken? next = null;
        if (page.Count > _pageSize)
        {
            page.RemoveAt(_pageSize);
            next = page[^1].Continuation;
        }
        return new(new Page<ActorView>(page, next, snapshot.AsOf));
    }

    public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var context = Elsa.Workflows.Engine.Durable.FoundationJournalPaging.Context(scope.Tenant, actor.Id);
        Span<byte> cursor = stackalloc byte[Elsa.Workflows.Engine.Durable.FoundationJournalPaging.Bookmark.Size];
        Elsa.Workflows.Engine.Durable.FoundationJournalPaging.Bookmark after = default;
        if (from is { } token)
        {
            if (!_store.TryOpenReadCursor(context, token.Value, cursor))
                throw new ArgumentException("The continuation does not match this actor journal.", nameof(from));
            after = Elsa.Workflows.Engine.Durable.FoundationJournalPaging.Bookmark.Read(cursor);
        }

        // A commit can write several entries. Resume within that commit when a page ends partway through it.
        var snapshot = _store.ReadFoundationJournal(scope.Tenant, actor.Id, after.Position, _pageSize + 1);
        var (entries, last) = Elsa.Workflows.Engine.Durable.FoundationJournalPaging.Read(
            snapshot.Rows.Select(row => (row.Position, row.Revision, row.Entries)), after, _pageSize);
        // The final nonempty page also carries a bookmark so a caller can follow the tail after catching up.
        if (entries.Count == 0) return new(new Page<JournalEntry>(entries, null, snapshot.AsOf));
        last.Write(cursor);
        return new(new Page<JournalEntry>(entries, new PageToken(_store.SealReadCursor(context, cursor)), snapshot.AsOf));
    }

    public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var context = JsonSerializer.SerializeToUtf8Bytes(new { Read = "actor-inbox-v2", scope.Tenant, Actor = actor.Id });
        Elsa.Workflows.Engine.Durable.ParkPageCursor? after = null;
        if (from is { } token)
        {
            if (!_store.TryOpenActorInboxCursor(context, token.Value, out var cursor))
                throw new ArgumentException("The continuation does not match this actor inbox.", nameof(from));
            after = cursor;
        }
        var snapshot = _store.ReadFoundationInbox(scope.Tenant, actor.Id, after, _pageSize + 1);
        var page = snapshot.Rows.Take(_pageSize).Select(Delivery).ToArray();
        PageToken? next = snapshot.Rows.Count > _pageSize
            ? new(_store.SealActorInboxCursor(context, snapshot.Rows[_pageSize - 1].Cursor)) : null;
        return new(new Page<DeliveryView>(page, next, snapshot.AsOf));
    }

    private DeliveryView Delivery(Elsa.Workflows.Engine.Durable.InMemoryStore.ActorDelivery row)
    {
        var message = row.Message;
        var id = message.Start is null && Elsa.Workflows.Engine.Durable.EventRouting.MatchFor(message) is { } match ? match.Event :
            (message.InboxKey.HasIssuedOrigin || message.InboxScope == Elsa.Workflows.Engine.Durable.InboxKey.EventCreatorScope) && message.StorageId is null ? _store.MessageHandle("inbox:" + message.Id) : message.Id;
        var state = row.KeptBy switch
        {
            Elsa.Workflows.Engine.Durable.ParkKeepReason.Arrived => DeliveryState.Arrived,
            Elsa.Workflows.Engine.Durable.ParkKeepReason.Consumed or Elsa.Workflows.Engine.Durable.ParkKeepReason.Selected => DeliveryState.Consumed,
            _ => row.Held ? DeliveryState.Held : DeliveryState.Pending
        };
        return new(row.Handle, id, message.Start is null ? message.Kind : Kinds.Start,
            row.Sender is { } sender ? new ActorRef(sender) : null, message.Due, state, row.Attempts,
            JsonSerializer.SerializeToUtf8Bytes(message).LongLength);
    }

    private ActorView View(string tenant, Elsa.Workflows.Engine.Durable.InMemoryStore.ActorCheckpoint checkpoint, long asOf)
    {
        var row = checkpoint.Row;
        ActorRef? parent = row.Parent is { } parentId && row.ParentCreation > 0
            ? new ActorRef(_store.ReferenceFor(tenant, new(parentId, row.ParentCreation)))
            : null;
        var header = new ActorHeader(new(checkpoint.Reference), row.Model, tenant, (ActorStatus)row.Status,
            row.Fault, parent, checkpoint.EndedAt, checkpoint.Header.TypeData, checkpoint.Header.Labels);
        var resolution = row switch
        {
            { ParkDiscard.Deletion: not null } or { ParkRecovery.Deletion: not null } => "deleting",
            { ParkDiscard.Kind: Elsa.Workflows.Engine.Durable.ParkClearKind.Terminate } => "terminating",
            { ParkDiscard.Kind: Elsa.Workflows.Engine.Durable.ParkClearKind.Discard } => "discarding",
            { ParkDiscard.Kind: Elsa.Workflows.Engine.Durable.ParkClearKind.Expiry } => "expiring",
            { ParkDiscard.Kind: Elsa.Workflows.Engine.Durable.ParkClearKind.Delete } => "deleting",
            { ParkRecovery: not null } => "recovering",
            _ => null
        };
        var park = checkpoint.Park is { } mark
            ? new ParkView(mark.At, resolution)
            : null;
        return new(header, _store.SealFoundationSelection(tenant, checkpoint), park, asOf);
    }

    // This store does not keep when an actor started, so the running ones come last.
    private static long SortAt(Elsa.Workflows.Engine.Durable.InMemoryStore.ActorCheckpoint actor) => actor.EndedAt ?? long.MaxValue;

    private static bool Matches(Elsa.Workflows.Engine.Durable.InMemoryStore.ActorCheckpoint actor, ActorQuery query, KeyValuePair<string, string>[] labels) =>
        (query.Type is null || query.Type == actor.Row.Model) &&
        (query.Status is null || query.Status == (ActorStatus)actor.Row.Status) &&
        (query.From is null || SortAt(actor) >= query.From) &&
        (query.To is null || SortAt(actor) <= query.To) &&
        (query.Parked is null || query.Parked == (actor.Park is not null)) &&
        labels.All(label => actor.Header.Labels.GetValueOrDefault(label.Key) == label.Value);
}
