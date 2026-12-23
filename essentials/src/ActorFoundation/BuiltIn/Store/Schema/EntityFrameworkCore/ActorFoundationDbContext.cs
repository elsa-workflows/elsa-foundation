using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

/// <summary>
/// The model of every table the Built-in Actor Foundation stores its state in. One context, so one migration set and
/// one history table covers them all.
/// </summary>
/// <remarks>
/// Slice 1 of ADR 0102: the engine still creates and uses its tables through its own installer. A test compares the
/// tables both create. The assembly declares no <c>[EfModule]</c> until startup uses the migrations: the operator commands
/// apply every declared module, and would create these tables beside or before the installer's.
/// </remarks>
public abstract class ActorFoundationDbContext(DbContextOptions options) : DbContext(options)
{
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        // Each index is declared for a query that needs it. EF would add one for every foreign key.
        configurationBuilder.Conventions.Remove<ForeignKeyIndexConvention>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasElsaDefaultSchema(this);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(ActorFoundationDbContext).Assembly);
        modelBuilder.MapSchemaFinalization(ActorFoundationEfModule.HistoryModuleName);
        ConfigureProvider(modelBuilder);
        modelBuilder.IndexSchemaVersionStamps();
    }

    /// <summary>Adds the parts of the model that a database writes in its own way.</summary>
    protected abstract void ConfigureProvider(ModelBuilder modelBuilder);

    /// <summary>Compares and orders text by its bytes, whatever the language of the database.</summary>
    protected static void ApplyOrdinalCollation(ModelBuilder modelBuilder, string providerName) =>
        EfOrdinalCollation.Apply(modelBuilder, providerName, modelBuilder.Model.GetEntityTypes().SelectMany(entity => entity.GetProperties())
            .Where(property => property.ClrType == typeof(string)).Select(property => property.Name).Distinct().ToArray());
}
