using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

/// <summary>Applies or validates the workflow engine migrations on a database that the host chose.</summary>
public static class EngineMigrations
{
    /// <param name="schema">Where the tables go, or null for the first schema of the connection's search path. The engine finds them through that path.</param>
    public static async Task ApplyPostgreSqlAsync(string connectionString, EfMigrateOptions options, string? schema = null,
        CancellationToken cancellationToken = default)
    {
        await using var context = new EnginePostgreSqlDbContext(
            Bind<EnginePostgreSqlDbContext>("PostgreSql", connectionString, schema));
        await EfDatabaseMigrator.ApplyAsync(context, EnginePostgreSqlDbContext.ExpectedProviderName, options, host: null, cancellationToken);
    }

    public static async Task ApplySqliteAsync(string connectionString, EfMigrateOptions options, CancellationToken cancellationToken = default)
    {
        await using var context = new EngineSqliteDbContext(
            Bind<EngineSqliteDbContext>("Sqlite", connectionString));
        await EfDatabaseMigrator.ApplyAsync(context, EngineSqliteDbContext.ExpectedProviderName, options, host: null, cancellationToken);
    }

    private static DbContextOptions<TContext> Bind<TContext>(string provider, string connectionString, string? schema = null)
        where TContext : EngineDbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.UseMigrationsFrom(builder, provider, connectionString, EngineEfModule.HistoryTableName,
            typeof(TContext).Assembly, schema);
        return builder.Options;
    }
}
