using Elsa.AI.Persistence.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.AI.Persistence.EntityFrameworkCore;

/// <summary>Assistant-owned session, record and audit model; installing the mappings in a consumer context is also supported.</summary>
public abstract class AssistantDbContext : DbContext
{
    protected AssistantDbContext(DbContextOptions options) : base(options) { }
    internal DbSet<AssistantSessionRow> Sessions => Set<AssistantSessionRow>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.AddAssistantModel(Database.ProviderName!);
        modelBuilder.MapSchemaFinalization(AssistantEfModule.HistoryModuleName);
        ConfigureProvider(modelBuilder);
        modelBuilder.IndexSchemaVersionStamps();
        EfOrdinalCollation.Apply(modelBuilder, Database.ProviderName!);
    }
    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);
}
