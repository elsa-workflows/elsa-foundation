using Elsa.Actors.Core;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Reads host projections and the actor journal using the same snapshot.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public abstract class ActorProjectionReader(Func<ActorDb> create)
{
    private ActorReadStore ActorStore => new(ct => StoreSnapshot.OpenAsync(create, ct), label =>
    {
        var keys = SelectKeys(label);
        return new ActorListKeys(keys.First, keys.Second);
    });

    protected abstract (byte[]? First, byte[]? Second) SelectKeys(KeyValuePair<string, string> label);

    public ActorReads OpenActorReads(FoundationReadCursor cursor, int pageSize) => new(ActorStore, cursor, pageSize);

    public Task<ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token) =>
        ActorStore.ReadStatusAsync(tenant, reference, token);

    public Task<string?> ReadStartFingerprintAsync(string tenant, string reference, CancellationToken token) =>
        ActorStore.ReadStartFingerprintAsync(tenant, reference, token);

    protected async Task<IReadOnlyList<T>> PendingAsync<T>(string tenant, string? after, int limit,
        Func<string, string, string, T> project, CancellationToken token)
    {
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        var page = await ActorBirths.ReadPendingAsync(snapshot.Engine, tenant, after, limit, token);
        return page.ConvertAll(row =>
        {
            var header = CreatorRows.Header(row.Reference, row.Start);
            return project(header.Reference, header.Type, header.TypeData);
        });
    }

    protected sealed record JournalWindow(string Id, int Partition, long? First, long? Last);

    protected sealed class Snapshot : IAsyncDisposable
    {
        private readonly StoreSnapshot _snapshot;

        internal Snapshot(StoreSnapshot snapshot) => _snapshot = snapshot;
        public DbContext Engine => _snapshot.Engine;
        public long Now => _snapshot.Now;
        public ValueTask DisposeAsync() => _snapshot.DisposeAsync();

        public async Task<JournalWindow?> FindJournalAsync(string tenant, string reference, CancellationToken token)
        {
            if (await _snapshot.FindActorAsync(tenant, reference, token) is not { } actor) return null;
            var bounds = await new JournalReader(_snapshot, actor).ReadBoundsAsync(token);
            return new(actor.Id, actor.Partition, bounds?.First, bounds?.Last);
        }
    }

    protected async Task<Snapshot> OpenAsync(CancellationToken token) =>
        new(await StoreSnapshot.OpenAsync(create, token));
}
