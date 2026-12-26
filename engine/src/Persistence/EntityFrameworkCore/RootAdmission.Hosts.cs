using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using StoredPartition = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.PartitionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class RootAdmission
{
    /// <summary>Refuses a store that a host cannot use, and returns its number of partitions.</summary>
    /// <param name="eventHost">What must deliver the public events of the store, when the host's context does not say so.</param>
    internal Task<int> VerifyAsync(CancellationToken token, RootPublicEventHost? eventHost = null) =>
        _store.RunAsync((store, ct) => VerifyAsync(store, eventHost, ct), token, readOnly: true);

    /// <summary>
    /// Refuses a store that a host cannot run workflows on, and returns its number of partitions. The first host decides which actor owns
    /// the schedules of the store.
    /// </summary>
    /// <param name="scheduleActor">The type of the actor that owns the schedules, or null when the hosts have none.</param>
    /// <param name="eventHost"><inheritdoc cref="VerifyAsync(CancellationToken, RootPublicEventHost?)"/></param>
    internal Task<int> VerifyOwnerAsync(string? scheduleActor, CancellationToken token, RootPublicEventHost? eventHost = null) =>
        _store.RunAsync(async (store, ct) =>
        {
            var partitions = await VerifyAsync(store, eventHost, ct);
            await RootScheduleOwnerMode.BindAsync(store.Engine, scheduleActor, ct);
            return partitions;
        }, token);

    private static async Task<int> VerifyAsync(StoreTransaction store, RootPublicEventHost? eventHost, CancellationToken token)
    {
        if (eventHost is null) await RootPublicEventHost.ReadAsync(store.Db, token);
        else await RootPublicEventHost.RequireAsync(store.Db, eventHost, token);
        await RootAuthoredStandaloneEvents.ReadTenantAsync(store.Db, token);
        await RequirePartitionsAsync(store.Engine, store.Issuer.PartitionCount, token);
        await EfStore.RequireWorkerIndexesAsync(store.Db, token);
        return store.Issuer.PartitionCount;
    }

    /// <summary>Refuses a store whose partitions are not the numbers from 0 to <paramref name="count"/>.</summary>
    internal static async Task RequirePartitionsAsync(ActorFoundationDbContext engine, int count, CancellationToken token)
    {
        var installed = await engine.Set<StoredPartition>().Select(partition => partition.Id).Order().ToListAsync(token);
        if (count == 0 || !installed.SequenceEqual(Enumerable.Range(0, count)))
            throw new StoreFormatException("The store does not have the partitions that it was installed with.");
    }
}
