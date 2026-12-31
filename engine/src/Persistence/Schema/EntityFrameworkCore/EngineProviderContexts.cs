using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

public sealed class EnginePostgreSqlDbContext(DbContextOptions<EnginePostgreSqlDbContext> options) : EngineDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.PostgreSql;

    string? IEfMigrationPrecondition.GetScriptSql() => EngineScriptPrecondition.PostgreSql(this);

    Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken) => EngineStorePrecondition.GetRefusalAsync(
        this, $"SELECT to_regclass('{EngineStorePrecondition.Table(this, EngineStorePrecondition.MarkerTable)}') IS NOT NULL AS \"Value\"",
        cancellationToken);

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        NumberRows(modelBuilder, "Npgsql:ValueGenerationStrategy", "bigserial");

        ActorMappings.PostgreSql(modelBuilder);
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
        MapDocuments(modelBuilder, "jsonb");
    }
}

public sealed class EngineSqliteDbContext(DbContextOptions<EngineSqliteDbContext> options) : EngineDbContext(options),
    IEfMigrationPrecondition
{
    public const string ExpectedProviderName = EfProviderNames.Sqlite;

    Task<string?> IEfMigrationPrecondition.GetRefusalAsync(CancellationToken cancellationToken) => EngineStorePrecondition.GetRefusalAsync(
        this, "SELECT EXISTS (SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'elsa_engine_store_version') AS \"Value\"", cancellationToken);

    protected override void ConfigureProvider(ModelBuilder modelBuilder)
    {
        ActorMappings.Sqlite(modelBuilder);
        ApplyOrdinalCollation(modelBuilder, ExpectedProviderName);
    }
}
