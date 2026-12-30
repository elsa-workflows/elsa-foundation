using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Configuration;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

public abstract class EngineDbContext(DbContextOptions options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.ApplyConfiguration(new StoreVersionConfiguration());
        ActorMappings.Apply(modelBuilder);
        WorkflowMappings.Apply(modelBuilder);
        modelBuilder.MapSchemaFinalization(EngineEfModule.HistoryModuleName);
        ActorMappings.MapByteCount(modelBuilder).HasName("octet_length").IsBuiltIn();
        ConfigureProvider(modelBuilder);
        modelBuilder.IndexSchemaVersionStamps();
    }

    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);

    protected static void NumberRows(ModelBuilder modelBuilder, string strategyAnnotation, string columnType)
    {
        modelBuilder.Model.RemoveAnnotation(strategyAnnotation);
        ActorMappings.NumberMessages(modelBuilder, strategyAnnotation, columnType);
        WorkflowMappings.NumberEvents(modelBuilder, strategyAnnotation, columnType);
    }

    protected static void RewriteCheckConstraints(IMutableEntityType entity, Func<string, string> rewrite)
    {
        foreach (var constraint in entity.GetCheckConstraints().ToArray())
        {
            entity.RemoveCheckConstraint(constraint.ModelName);
            entity.AddCheckConstraint(constraint.ModelName, rewrite(constraint.Sql));
        }
    }

    protected static void ApplyOrdinalCollation(ModelBuilder modelBuilder, string providerName) =>
        EfOrdinalCollation.Apply(modelBuilder, providerName, modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
            .Where(property => property.ClrType == typeof(string)).Select(property => property.Name).Distinct().ToArray());

    protected static void CheckTenants(ModelBuilder modelBuilder, string sql) => ActorMappings.CheckTenants(modelBuilder, sql);
    protected static void AddNodeSignals(ModelBuilder modelBuilder, string numberType) => ActorMappings.AddNodeSignals(modelBuilder, numberType);
    protected static void IndexOperatorCommands(ModelBuilder modelBuilder, string? includeAnnotation = null) =>
        ActorMappings.IndexOperatorCommands(modelBuilder, includeAnnotation);
    protected static void MapDocuments(ModelBuilder modelBuilder, string columnType) => ActorMappings.MapDocuments(modelBuilder, columnType);
}
