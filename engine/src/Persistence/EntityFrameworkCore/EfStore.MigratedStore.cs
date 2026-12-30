using Microsoft.EntityFrameworkCore;
using StoredVersion = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.StoreVersionEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// The store whose tables the EF migrations create (ADR 0102 section 2). The migrations also write the version marker. What is left is
/// data only this host knows: how many partitions there are, a random key, and the actor type and publisher that the store belongs to.
/// </summary>
internal static partial class EfStore
{
    /// <summary>
    /// Writes the starting rows of a new store, or checks that an existing store belongs to this host. It creates no database
    /// objects, so a host that validates its migrations needs no permission to.
    /// </summary>
    internal static Task PrepareMigratedStoreAsync(EngineDb db, int partitions, CancellationToken token) =>
        db.PrepareAsync(partitions, token);
}

public partial class EngineDb
{
    internal Task PrepareAsync(int partitions, CancellationToken token) => PrepareStoreAsync<StoredVersion>(partitions, token);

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
