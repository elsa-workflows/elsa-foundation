using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;

namespace Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;

/// <summary>Applies or validates the Actor Foundation migrations on a database that the host chose.</summary>
public static class ActorFoundationMigrations
{
    public static async Task ApplyPostgreSqlAsync(string connectionString, EfMigrateOptions options, CancellationToken cancellationToken = default)
    {
        await using var context = new ActorFoundationPostgreSqlDbContext(
            Bind<ActorFoundationPostgreSqlDbContext>("PostgreSql", connectionString));
        await EfDatabaseMigrator.ApplyAsync(context, ActorFoundationPostgreSqlDbContext.ExpectedProviderName, options, host: null, cancellationToken);
    }

    public static async Task ApplySqliteAsync(string connectionString, EfMigrateOptions options, CancellationToken cancellationToken = default)
    {
        await using var context = new ActorFoundationSqliteDbContext(
            Bind<ActorFoundationSqliteDbContext>("Sqlite", connectionString));
        await EfDatabaseMigrator.ApplyAsync(context, ActorFoundationSqliteDbContext.ExpectedProviderName, options, host: null, cancellationToken);
    }

    private static DbContextOptions<TContext> Bind<TContext>(string provider, string connectionString) where TContext : ActorFoundationDbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.UseMigrationsFrom(builder, provider, connectionString, ActorFoundationEfModule.HistoryTableName,
            typeof(TContext).Assembly);
        return builder.Options;
    }
}
