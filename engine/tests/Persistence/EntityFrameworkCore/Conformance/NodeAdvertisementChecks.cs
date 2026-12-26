using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

internal static class NodeAdvertisementChecks
{
    internal static async Task Run(Func<EngineDb> create, IWorkerStore store)
    {
        var lease = TimeSpan.FromMinutes(1);
        const string owner = "format-owner";
        const string other = "format-other";

        await store.HeartbeatAsync(owner, lease);
        var joined = await Read(owner);
        Check.That(Advertises(joined) && joined.LeaseUntil == 0,
            "membership insert advertises all three families without acquiring a lease");

        await Stale(owner);
        var take = await store.TakeAsync(0, owner, lease);
        Check.That(take is { Epoch: 1 } && Renewed(await Read(owner)),
            "a take replaces all three stale values and renews from the store clock");

        await Stale(owner);
        var until = (await Read(owner)).LeaseUntil;
        await store.HeartbeatAsync(owner, lease);
        var membership = await Read(owner);
        Check.That(Advertises(membership) && membership.LeaseUntil == until,
            "membership update replaces all three values and preserves the existing lease deadline");

        await Stale(owner);
        var beat = await store.NodeHeartbeatAsync(owner, lease, lease);
        var renewed = await Read(owner);
        Check.That(Renewed(renewed) && beat.Now == renewed.SeenAt && beat.Owned is [{ Partition: 0, Epoch: 1 }],
            "node heartbeat replaces all three values, renews the lease, and reads the owned epoch");

        await Stale(owner);
        var retake = await store.RetakeAsync(0, owner, 1, lease);
        Check.That(retake is { Epoch: 2 } && Renewed(await Read(owner)),
            "retake replaces all three stale values and preserves the renewed node deadline");

        var refused = await store.TakeAsync(0, other, lease);
        Check.That(refused is null && Renewed(await Read(other)), "a refused contender advertises its abilities on its own renewal");
        await using var final = create();
        Check.That(await final.Partitions.AsNoTracking().SingleAsync(p => p.Id == 0) is { Owner: owner, Epoch: 2 },
            "the active owner keeps its partition and epoch after the contender is refused");

        async Task<NodeEntity> Read(string id)
        {
            await using var db = create();
            return await db.Nodes.AsNoTracking().SingleAsync(row => row.Id == id);
        }

        async Task Stale(string id)
        {
            await using var db = create();
            await db.Nodes.Where(row => row.Id == id).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.ReadableStoreSchema, "1,2")
                .SetProperty(row => row.ReadableMessageProtocol, "2,3")
                .SetProperty(row => row.ReadableJournalCodec, "3,4"));
        }

        bool Renewed(NodeEntity row) => Advertises(row) && row.SeenAt > 0 &&
            row.LeaseUntil == row.SeenAt + (long)lease.TotalMilliseconds;
    }

    private static bool Advertises(NodeEntity row) =>
        row.ReadableStoreSchema == StoreFormat.Current.StoreSchema.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
        row.ReadableMessageProtocol == StoreFormat.Current.MessageProtocol.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
        row.ReadableJournalCodec == StoreFormat.Current.JournalCodec.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
