using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Agent.Persistence.EntityFrameworkCore;

/// <summary>Agent source tables; a consumer context can map them itself with AddSourceRevisions.</summary>
public abstract class AgentDbContext : DbContext
{
    protected AgentDbContext(DbContextOptions options) : base(options) { }
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.AddSourceRevisions(AgentEfModule.SourceTablePrefix, Database.ProviderName!);
        modelBuilder.MapSchemaFinalization(AgentEfModule.HistoryModuleName);
        modelBuilder.IndexSchemaVersionStamps();
        EfOrdinalCollation.Apply(modelBuilder, Database.ProviderName!);
    }
}
