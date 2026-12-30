using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Lists an actor whose row a check wrote itself.</summary>
public static class RootListFixture
{
    public static async Task<(InstanceStatus Status, long? ParkAt, long AsOf)?> ReadAsync(Func<ActorDb> open, string tenant,
        string reference, CancellationToken token)
    {
        var reads = new ActorReadStore(ct => StoreSnapshot.OpenActorSnapshotAsync(open, ct));
        return await reads.ReadActorAsync(tenant, reference, token) is { } row ? (row.Item.Status, row.Item.ParkAt, row.AsOf) : null;
    }

    public static async Task WriteAsync(ActorDb db, string actor, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var row = await engine.Set<StoredActor>().AsNoTracking().SingleAsync(row => row.Id == actor, token);
        var stored = await engine.Set<ActorListItemEntity>().SingleOrDefaultAsync(item => item.Tenant == row.Tenant && item.Reference == row.Reference, token);
        var item = HeldWorkflow.ListItem(db, row, stored?.SortAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (stored is null) engine.Add(item);
        else engine.Entry(stored).CurrentValues.SetValues(item);
        await engine.SaveChangesAsync(token);
    }
}
