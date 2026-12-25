using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.EntityFramework;
using Microsoft.EntityFrameworkCore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;

namespace Kernel.Native.Run;

/// <summary>Lists a workflow whose row a check wrote itself.</summary>
internal static class RootListFixture
{
    internal static async Task WriteAsync(KernelDb db, string actor, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var row = await engine.Set<StoredActor>().AsNoTracking().SingleAsync(row => row.Id == actor, token);
        var stored = await engine.Set<ActorListItemEntity>().SingleOrDefaultAsync(item => item.Tenant == row.Tenant && item.Reference == row.Reference, token);
        var item = HeldWorkflow.ListItem(dialect, row, stored?.SortAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (stored is null) engine.Add(item);
        else engine.Entry(stored).CurrentValues.SetValues(item);
        await engine.SaveChangesAsync(token);
    }
}
