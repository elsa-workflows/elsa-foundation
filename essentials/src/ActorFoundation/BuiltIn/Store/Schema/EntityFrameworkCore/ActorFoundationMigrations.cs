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

    // A previous preview may have installed the engine directly or used an incompatible initial migration.
    // In either case applying this build's initial migration would try to create tables that already exist.
    private static async Task RefuseEarlierPreviewAsync(ActorFoundationDbContext context, string hasMarker, CancellationToken cancellationToken)
    {
        // The marker first: another host may be applying the first migration now, which adds the marker and the history together.
        if (!await context.Database.CanConnectAsync(cancellationToken) ||
            !await context.Database.SqlQueryRaw<bool>(hasMarker).SingleAsync(cancellationToken))
            return;

        var applied = await context.Database.GetAppliedMigrationsAsync(cancellationToken);
        if (!applied.Contains(context.Database.GetMigrations().First(), StringComparer.Ordinal))
            throw new InvalidOperationException("The workflow engine tables belong to an earlier Elsa preview or a different migration history. " +
                "Use a new database for this build or run the engine version that created the store.");
    }

    private static DbContextOptions<TContext> Bind<TContext>(string provider, string connectionString) where TContext : ActorFoundationDbContext
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        EfRelationalProviderBinding.UseMigrationsFrom(builder, provider, connectionString, ActorFoundationEfModule.HistoryTableName,
            typeof(TContext).Assembly);
        return builder.Options;
    }
}
