using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using ReferenceIssuerEntity = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.ReferenceIssuerEntity;

namespace Kernel.EntityFramework;

/// <summary>What signs the references of a store. The installation of the store makes it.</summary>
internal static class StoreIssuer
{
    internal static async Task<RootIssuer> ReadAsync(KernelDb db, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await FindAsync(engine, token) ?? throw Missing();
    }

    internal static Task<RootIssuer?> FindAsync(ActorFoundationDbContext engine, CancellationToken token) =>
        engine.Set<ReferenceIssuerEntity>().Select(issuer => new RootIssuer(issuer.Key, issuer.PartitionCount)).SingleOrDefaultAsync(token);

    internal static StoreFormatException Missing() => new("The store has no issuer of references.");
}
