using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Immutable choice of owner mode and auxiliary actor type for a shared shipped store.</summary>
internal static class RootScheduleOwnerMode
{
    internal const string Table = "elsa_engine_schedule_owner_mode";

    // Seed only as part of creating the store. A missing row on an existing store is damage, not an unbound owner.
    internal static void ConfigureModel(ModelBuilder model, bool sqlite)
    {
        model.Entity<OwnerModeRow>(entity =>
        {
            entity.ToTable(Table, table => table.HasCheckConstraint("CK_elsa_engine_schedule_owner_mode_Singleton", """ "Singleton" = 1 """));
            entity.HasKey(row => row.Singleton);
            entity.Property(row => row.Singleton).ValueGeneratedNever();
            entity.Property(row => row.ScheduleActor).UseCollation(sqlite ? "BINARY" : "C");
            entity.HasData(new OwnerModeRow { Singleton = 1 });
        });
    }

    internal static async Task BindAsync(ActorFoundationDbContext engine, string? auxiliaryActor, CancellationToken token)
    {
        // Null is unbound; an empty actor type is a bound standalone owner. A contender never overwrites the winner.
        var expected = auxiliaryActor ?? "";
        await engine.Set<ScheduleOwnerModeEntity>().Where(mode => mode.ScheduleActor == null)
            .ExecuteUpdateAsync(set => set.SetProperty(mode => mode.ScheduleActor, expected), token);
        await RequireAsync(engine, expected, token);
    }

    internal static async Task RequireAsync(ActorFoundationDbContext engine, string expected, CancellationToken token)
    {
        var saved = await engine.Set<ScheduleOwnerModeEntity>().AsNoTracking().SingleOrDefaultAsync(token);
        if (saved is null)
            throw new StoreFormatException("The schedule owner mode is missing from the installed root store.");
        if (saved.ScheduleActor is null)
            throw new NotSupportedException("Start the managed schedule owner before admitting schedule work.");
        if (!StringComparer.Ordinal.Equals(saved.ScheduleActor, expected))
            throw new NotSupportedException("This root store is bound to a different schedule owner mode or actor type.");
    }

    private sealed class OwnerModeRow
    {
        public int Singleton { get; init; }
        public string? ScheduleActor { get; init; }
    }
}
