using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using ReferenceIssuerEntity = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.ReferenceIssuerEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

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
