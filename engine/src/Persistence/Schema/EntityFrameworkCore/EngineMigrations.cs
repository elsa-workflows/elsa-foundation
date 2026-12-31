using Elsa.Persistence.Core.PostgreSql;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;

/// <summary>Applies or validates the workflow engine migrations on a database that the host chose.</summary>
public static class EngineMigrations
{
    /// <param name="provider">The database, by a name that every EF module accepts.</param>
    /// <param name="schema">
    /// Where the tables go, or null for the schema where the connection finds a table without one: the first of its search path on PostgreSQL,
    /// the default schema of its user on SQL Server. The engine names no schema, so it finds its tables only there.
    /// </param>
    /// <param name="dataSources">Where a PostgreSQL connection comes from when its string holds no password, or null for the string alone.</param>
    public static async Task ApplyAsync(string provider, string connectionString, EfMigrateOptions options, string? schema = null,
        IPostgreSqlDataSources? dataSources = null, CancellationToken cancellationToken = default)
    {
        await using var context = EfRelationalProviderBinding.Select<Func<EngineDbContext>>(provider, EngineEfModule.ModuleName,
            sqlite: () => new EngineSqliteDbContext(Bind<EngineSqliteDbContext>()),
            sqlServer: () => new EngineSqlServerDbContext(Bind<EngineSqlServerDbContext>()),
            postgreSql: () => new EnginePostgreSqlDbContext(Bind<EnginePostgreSqlDbContext>()),
            mySql: () => new EngineMySqlDbContext(Bind<EngineMySqlDbContext>()))();
        if (schema is not null && context is EngineSqlServerDbContext sqlServer) await sqlServer.RequireDefaultSchemaAsync(schema, cancellationToken);
        await EfDatabaseMigrator.ApplyAsync(context, EfRelationalProviderBinding.ExpectedProviderName(provider), options, host: null, cancellationToken);

        DbContextOptions<TContext> Bind<TContext>() where TContext : EngineDbContext
        {
            var builder = new DbContextOptionsBuilder<TContext>();
            EfRelationalProviderBinding.UseMigrationsFrom(builder, provider, connectionString, EngineEfModule.HistoryTableName,
                typeof(TContext).Assembly, schema, dataSources);
            return builder.Options;
        }
    }
}
