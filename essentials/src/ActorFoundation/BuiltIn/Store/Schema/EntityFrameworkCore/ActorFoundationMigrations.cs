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
        await RefuseEarlierPreviewAsync(context, "SELECT to_regclass('\"KernelStoreVersions\"') IS NOT NULL AS \"Value\"", cancellationToken);
        await EfDatabaseMigrator.ApplyAsync(context, ActorFoundationPostgreSqlDbContext.ExpectedProviderName, options, host: null, cancellationToken);
    }

    public static async Task ApplySqliteAsync(string connectionString, EfMigrateOptions options, CancellationToken cancellationToken = default)
    {
        await using var context = new ActorFoundationSqliteDbContext(
            Bind<ActorFoundationSqliteDbContext>("Sqlite", connectionString));
        await RefuseEarlierPreviewAsync(context, "SELECT EXISTS (SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'KernelStoreVersions') AS \"Value\"", cancellationToken);
        await EfDatabaseMigrator.ApplyAsync(context, ActorFoundationSqliteDbContext.ExpectedProviderName, options, host: null, cancellationToken);
    }

    // Earlier previews created these tables themselves. Their data cannot be kept, so say that before a migration fails on a table.
    private static async Task RefuseEarlierPreviewAsync(ActorFoundationDbContext context, string hasMarker, CancellationToken cancellationToken)
    {
        // The marker first: another host may be applying the first migration now, which adds the marker and the history together.
        if (!await context.Database.CanConnectAsync(cancellationToken) ||
            !await context.Database.SqlQueryRaw<bool>(hasMarker).SingleAsync(cancellationToken) ||
            (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).Any())
            return;
        throw new InvalidOperationException("This database holds workflow engine tables that an earlier Elsa preview created. " +
            "They cannot be upgraded. Use a new database, or delete the engine's tables, and start again.");
    }

    private static DbContextOptions<TContext> Bind<TContext>(string provider, string connectionString) where TContext : ActorFoundationDbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.UseMigrationsFrom(builder, provider, connectionString, ActorFoundationEfModule.HistoryTableName,
            typeof(TContext).Assembly);
        return builder.Options;
    }
}
