using Microsoft.EntityFrameworkCore;
using StoredVersion = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.StoreVersionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public partial class EngineDb
{
    /// <summary>
    /// Writes the starting rows of a migrated store or checks that it belongs to this host. The migrations
    /// create the tables and version marker (ADR 0102 section 2). The host supplies the partition count, a
    /// random key, the actor type and the publisher. Validation requires no permission to create objects.
    /// </summary>
    /// <param name="partitions">How many ordinary partitions a new store gets.</param>
    /// <param name="token">Stops the work.</param>
    /// <param name="groups">How many partition groups the store has at least.</param>
    internal Task PrepareMigratedStoreAsync(int partitions, CancellationToken token, int groups = 0) =>
        PrepareStoreAsync<StoredVersion>(partitions, groups, token);

    protected override async Task InstallHostAsync(bool create, CancellationToken token)
    {
        await RootPublicEventHost.InstallAsync(this, PublicEventHost, create, token);
        await RootAuthoredStandaloneEvents.InstallAsync(this, create, token);
    }

    internal Schema.EntityFrameworkCore.EngineDbContext Open() => (Schema.EntityFrameworkCore.EngineDbContext)OpenProjection();
    internal Task<long> TimeAsync(CancellationToken token) => ReadTimeAsync(token);
    internal new IQueryable<T> HoldShared<T>(DbContext context, string where, params object[] values) where T : class =>
        base.HoldShared<T>(context, where, values);
    internal new IQueryable<T> Hold<T>(DbContext context, string where, params object[] values) where T : class =>
        base.Hold<T>(context, where, values);
    internal new IQueryable<T> HoldFree<T>(DbContext context, string where, string order, int count, params object[] values) where T : class =>
        base.HoldFree<T>(context, where, order, count, values);
    internal new string AddEventHorizon => base.AddEventHorizon;
    internal static string TenantOf(SubscriptionRow wait) => SubscriptionTenant(wait)!;
}
