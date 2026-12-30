using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredWait = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Tracks the earlier events each actor subscription still has to read. The caller locks the key before changing a wait.</summary>
internal static class SubscriptionCatchUp
{
    /// <summary>The waits that are not stored yet. A wait that is there already does not get the kept events a second time.</summary>
    internal static async Task<SubscriptionRow[]> NewAsync(EngineDb db, SubscriptionRow[] proposed, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        var (keys, actors) = (Array.ConvertAll(proposed, wait => wait.Key), Array.ConvertAll(proposed, wait => wait.Instance));
        var stored = await engine.Set<StoredWait>().Where(wait => keys.Contains(wait.Key) && actors.Contains(wait.Actor))
            .Select(wait => new { wait.Key, wait.Actor, wait.Wait }).ToHashSetAsync(token);
        return Array.FindAll(proposed, wait => !stored.Contains(new { wait.Key, Actor = wait.Instance, wait.Wait }));
    }

    /// <summary>A position in the caller's query of published events for one tenant.</summary>
    internal sealed class Publication
    {
        internal required string Key { get; init; }
        internal required long Ordinal { get; init; }
    }

    // The subquery captures the last ordinal in the same statement that reads the subscriptions.
    internal static async Task CaptureAsync(DbContext engine, string tenant, IEnumerable<SubscriptionRow> added,
        IQueryable<Publication> publications, long retainFrom, CancellationToken token)
    {
        var (keys, actors) = (added.Select(wait => wait.Key).ToArray(), added.Select(wait => wait.Instance).ToArray());
        var stored = await engine.Set<StoredWait>().Where(wait => keys.Contains(wait.Key) && actors.Contains(wait.Actor))
            .Select(wait => new { Wait = wait, Last = publications.Where(row => row.Key == wait.Key).Max(row => (long?)row.Ordinal) })
            .ToDictionaryAsync(row => (row.Wait.Key, row.Wait.Actor, row.Wait.Wait), token);
        foreach (var wait in added)
        {
            var (row, last) = stored.TryGetValue((wait.Key, wait.Instance, wait.Wait), out var found) ? (found.Wait, found.Last) : throw RowsChanged();
            (row.Tenant, row.Registration, row.RetainFrom, row.CatchAfter, row.CatchThrough) = (tenant, Guid.NewGuid().ToString("N"), retainFrom, 0, last);
        }
    }

    internal static Task<WaitBehind?> NextAsync(DbContext engine, CancellationToken token) =>
        engine.Set<StoredWait>().Where(wait => wait.CatchThrough != null)
            .OrderBy(wait => wait.Key).ThenBy(wait => wait.Actor).ThenBy(wait => wait.Wait)
            .Select(wait => new WaitBehind(wait.Key, wait.Actor, wait.Wait, wait.Registration!)).FirstOrDefaultAsync(token);

    internal static async Task<UnseenEvents?> HoldAsync(StoreTransaction store, WaitBehind wait, CancellationToken token)
    {
        // The workflow is held first, so that it cannot end or stop waiting meanwhile.
        var workflow = await store.Dialect.HoldShared<StoredActor>(store.Engine, "\"Id\" = {0}", wait.Actor).Select(row => new
        {
            row.Partition, row.Reference, Runs = row.Status == (int)InstanceStatus.Running && !row.Retired && row.ParkAt == null
        }).SingleOrDefaultAsync(token);
        var row = await Find(store.Engine, wait).AsNoTracking().SingleOrDefaultAsync(token);
        if (row is not { Tenant: { } tenant, CatchAfter: { } after, CatchThrough: { } through, RetainFrom: { } retainFrom }) return null;
        return new(tenant, wait.Key, after, through, retainFrom,
            workflow is { Runs: true, Reference: { } reference } ? new(wait.Actor, wait.Wait, workflow.Partition, reference) : null);
    }

    internal static async Task AdvanceAsync(DbContext engine, WaitBehind wait, long seen, CancellationToken token)
    {
        var row = await Find(engine, wait).SingleAsync(token);
        (row.CatchAfter, row.CatchThrough) = (seen, row.CatchThrough > seen ? row.CatchThrough : null);
    }

    internal static Task ForgetAsync(DbContext engine, WaitBehind wait, CancellationToken token) =>
        Find(engine, wait).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Tenant, (string?)null).SetProperty(row => row.Registration, (string?)null).SetProperty(row => row.RetainFrom, (long?)null)
            .SetProperty(row => row.CatchAfter, (long?)null).SetProperty(row => row.CatchThrough, (long?)null), token);

    // A replacement can have the same key, actor and wait name. Only the original registration may advance.
    private static IQueryable<StoredWait> Find(DbContext engine, WaitBehind wait) => engine.Set<StoredWait>()
        .Where(row => row.Key == wait.Key && row.Actor == wait.Actor && row.Wait == wait.Wait && row.Registration == wait.Registration);

    internal sealed class Window
    {
        internal required string? Tenant { get; init; }
        internal required string Key { get; init; }
        internal required long? RetainFrom { get; init; }
        internal required long? CatchAfter { get; init; }
        internal required long? CatchThrough { get; init; }
    }

    internal static IQueryable<Window> Windows(DbContext engine) =>
        engine.Set<StoredWait>().Select(wait => new Window
        {
            Tenant = wait.Tenant, Key = wait.Key, RetainFrom = wait.RetainFrom, CatchAfter = wait.CatchAfter, CatchThrough = wait.CatchThrough
        });

    private static StoreFormatException RowsChanged() => new("The public event live wait rows changed under the key lock.");
}
