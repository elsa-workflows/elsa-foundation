using System.Data.Common;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;
using StoredPartition = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.PartitionEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

public sealed class PartitionLock : IAsyncDisposable
{
    private readonly StoreTransaction _store;
    private PartitionLock(StoreTransaction store) => _store = store;
    public static async Task<PartitionLock> OpenAsync(Func<ActorDb> create) => new(await StoreTransaction.OpenAsync(create, default));
    public static async Task<PartitionLock> JoinAsync(Func<ActorDb> create, DbTransaction transaction) =>
        new(await StoreTransaction.JoinAsync(create, transaction, default));
    public void SetCommandTimeout(TimeSpan timeout) => _store.Engine.Database.SetCommandTimeout(timeout);
    public Task HoldAsync() => _store.Dialect.Hold<StoredPartition>(_store.Engine, "\"Id\" = {0}", 0).AsNoTracking().SingleAsync();
    public ValueTask DisposeAsync() => _store.DisposeAsync();
}

public sealed class PartitionSnapshot : IAsyncDisposable
{
    private readonly StoreSnapshot _snapshot;
    private PartitionSnapshot(StoreSnapshot snapshot) => _snapshot = snapshot;
    public static async Task<PartitionSnapshot> OpenAsync(Func<ActorDb> create) => new(await StoreSnapshot.OpenAsync(create, default));
    public Task<int> CountAsync() => _snapshot.Engine.Set<StoredPartition>().CountAsync();
    public ValueTask DisposeAsync() => _snapshot.DisposeAsync();
}
