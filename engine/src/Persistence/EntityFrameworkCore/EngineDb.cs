using System.Runtime.CompilerServices;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

public partial class EngineDb : ActorDb
{
    internal EngineDb(DbContextOptions<EngineDb> options, RootPublicEventHost? publicEventHost = null) : base(options)
    {
        HostOptions = options;
        PublicEventHost = publicEventHost;
    }

    /// <summary>The options that the host made. EF gives every context a copy of its own.</summary>
    internal DbContextOptions<EngineDb> HostOptions { get; }

    internal RootPublicEventHost? PublicEventHost { get; }

    private static readonly SharedOptions<EngineSqliteDbContext> SqliteOptions = new(options => options.UseSqlite());
    private static readonly SharedOptions<EngineSqlServerDbContext> SqlServerOptions = new(options => options.UseSqlServer());
    private static readonly SharedOptions<EngineMySqlDbContext> MySqlOptions = new(options => options.UseMySQL());
    private static readonly SharedOptions<EnginePostgreSqlDbContext> PostgreSqlOptions = new(options => options.UseNpgsql());

    protected override void ValidateScheduleControl(Elsa.Actors.Admissions.RootAdmissionWire.StoredScheduleControl control,
        string operation, string kind, string? payload) => Elsa.Workflows.Engine.Actors.ScheduleControlIntent.RequireStored(control, operation, kind, payload);

    protected override DbContext CreateStoreContext() =>
        Database.IsNpgsql() ? new EnginePostgreSqlDbContext(PostgreSqlOptions.For(HostOptions))
        : Database.IsSqlite() ? new EngineSqliteDbContext(SqliteOptions.For(HostOptions))
        : Database.IsSqlServer() ? new EngineSqlServerDbContext(SqlServerOptions.For(HostOptions))
        : Database.ProviderName == EfProviderNames.MySql ? new EngineMySqlDbContext(MySqlOptions.For(HostOptions))
        : throw new NotSupportedException("The engine's store has no dialect for this database.");

    /// <summary>
    /// The options of the engine's context, with the interceptors and the logging of the host's context. They are made once for a host,
    /// because EF takes long to compare new ones.
    /// </summary>
    private sealed class SharedOptions<TContext>(Action<DbContextOptionsBuilder<TContext>> useDatabase) where TContext : DbContext
    {
        private readonly ConditionalWeakTable<DbContextOptions<EngineDb>, DbContextOptions<TContext>> _options = new();

        internal DbContextOptions<TContext> For(DbContextOptions<EngineDb> host) => _options.GetValue(host, host =>
        {
            var shared = host.FindExtension<CoreOptionsExtension>()!;
            var options = new DbContextOptionsBuilder<TContext>().UseLoggerFactory(shared.LoggerFactory);
            if (shared.Interceptors is { } interceptors) options.AddInterceptors(interceptors);
            useDatabase(options);
            return options.Options;
        });
    }
}
