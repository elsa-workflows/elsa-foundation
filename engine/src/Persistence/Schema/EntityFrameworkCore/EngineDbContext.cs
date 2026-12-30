using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Configuration;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

/// <summary>
/// The model of every table the workflow engine stores its state in. One context, so one migration set and
/// one history table covers them all.
/// </summary>
/// <remarks>
/// The migrations create the tables of the store that Elsa ships (ADR 0102). The engine's background jobs use this context. The rest of
/// the engine still has its own, <c>EngineDb</c>. The store without runs, which only tests use, creates its tables itself.
/// </remarks>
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

    /// <summary>Adds the parts of the model that a database writes in its own way.</summary>
    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);

    /// <summary>
    /// Lets the database number the messages, publications and event starts. The type of the column says so, because the provider's own
    /// way would need its package in the migrations.
    /// </summary>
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

    /// <summary>Compares and orders text by its bytes, whatever the language of the database.</summary>
    protected static void ApplyOrdinalCollation(ModelBuilder modelBuilder, string providerName) =>
        EfOrdinalCollation.Apply(modelBuilder, providerName, modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
            .Where(property => property.ClrType == typeof(string)).Select(property => property.Name).Distinct().ToArray());

    /// <summary>A tenant's name takes part in ids and addresses. <paramref name="sql"/> admits 1 to 64 of a-z, 0-9 and the hyphen.</summary>
    protected static void CheckTenants(ModelBuilder modelBuilder, string sql) => ActorMappings.CheckTenants(modelBuilder, sql);
    /// <summary>Adds the table through which nodes reach each other, on a database that can't notify its clients.</summary>
    protected static void AddNodeSignals(ModelBuilder modelBuilder, string numberType) => ActorMappings.AddNodeSignals(modelBuilder, numberType);
    protected static void IndexOperatorCommands(ModelBuilder modelBuilder, string? includeAnnotation = null) =>
        ActorMappings.IndexOperatorCommands(modelBuilder, includeAnnotation);
    protected static void MapDocuments(ModelBuilder modelBuilder, string columnType) => ActorMappings.MapDocuments(modelBuilder, columnType);
}
