using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Reads unmodified snapshot data through the provider while the test host supplies the database factory.</summary>
public sealed class SnapshotProbe(Func<ActorDb> create)
{
    private readonly ActorReadStore _reads = new(token => StoreSnapshot.OpenActorSnapshotAsync(create, token));

    public sealed record Item(string Reference, string Type, InstanceStatus Status, long? EndedAt, long? TerminalRevision,
        long? ParkAt, string? ParkFault, long? ParkRevision, string? ParentReference);
    public readonly record struct Bookmark(long SortAt, string? Reference);
    public sealed record Page(IReadOnlyList<Item> Items);

    private static Item Project(RootListItem item) =>
        new(item.Reference, item.Type, item.Status, item.EndedAt, item.TerminalRevision, item.ParkAt, item.ParkFault,
            item.ParkRevision, item.ParentReference);

    public async Task<(Item Item, long AsOf)?> ReadActorAsync(string tenant, string reference, CancellationToken token) =>
        await _reads.ReadActorAsync(tenant, reference, token) is { } read ? (Project(read.Item), read.AsOf) : null;

    public async Task<Page> ListActorsAsync(string tenant, ActorCore.ActorQuery query, Bookmark after, int limit, CancellationToken token) =>
        new([.. (await _reads.ListActorsAsync(tenant, query, new(after.SortAt, after.Reference), limit, token)).Items.Select(Project)]);

    public Task ReadJournalAsync(string tenant, string reference, long from, int limit, CancellationToken token) =>
        _reads.ReadJournalAsync(tenant, reference, from, limit, token);
    public Task ReadInboxAsync(string tenant, string reference, long after, int limit, CancellationToken token) =>
        _reads.ReadInboxAsync(tenant, reference, after, limit, token);
    public Task<bool> IsDeletedAsync(string tenant, string reference, CancellationToken token) =>
        _reads.IsDeletedAsync(tenant, reference, token);
    public Task<bool> CanRecoverAsync(string tenant, string reference, ParkStamp mark, ActorCore.RecoverMode mode, CancellationToken token) =>
        _reads.CanRecoverAsync(tenant, reference, new(mark.Revision, mark.At), mode, token);
}
