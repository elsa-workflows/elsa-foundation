using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Immutable choice of owner mode and auxiliary actor type for a shared shipped store.</summary>
internal static class RootScheduleOwnerMode
{
    internal static async Task BindAsync(EngineDbContext engine, string? auxiliaryActor, CancellationToken token)
    {
        // Null is unbound; an empty actor type is a bound standalone owner. A contender never overwrites the winner.
        var expected = auxiliaryActor ?? "";
        await engine.Set<ScheduleOwnerModeEntity>().Where(mode => mode.ScheduleActor == null)
            .ExecuteUpdateAsync(set => set.SetProperty(mode => mode.ScheduleActor, expected), token);
        await RequireAsync(engine, expected, token);
    }

    internal static async Task RequireAsync(EngineDbContext engine, string expected, CancellationToken token)
    {
        var saved = await engine.Set<ScheduleOwnerModeEntity>().AsNoTracking().SingleOrDefaultAsync(token);
        if (saved is null)
            throw new StoreFormatException("The schedule owner mode is missing from the installed root store.");
        if (saved.ScheduleActor is null)
            throw new NotSupportedException("Start the managed schedule owner before admitting schedule work.");
        if (!StringComparer.Ordinal.Equals(saved.ScheduleActor, expected))
            throw new NotSupportedException("This root store is bound to a different schedule owner mode or actor type.");
    }
}
