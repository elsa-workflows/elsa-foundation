using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore;

public static class PacedCallsEntityFrameworkCoreServiceCollectionExtensions
{
    private static readonly EfModuleBinding Binding = EfModuleBinding.For(typeof(PacedCallsDbContext));

    /// <summary>Keeps paced calls in a relational database. Without a connection string or name, the host's default connection is used.</summary>
    public static IServiceCollection AddPacedCallsEntityFrameworkCore(this IServiceCollection services, string provider,
        string? connectionString = null, string? connectionName = null, string? schema = null)
    {
        Binding.Select<Action>(provider,
            AddStore<PacedCallsSqliteDbContext>, AddStore<PacedCallsSqlServerDbContext>,
            AddStore<PacedCallsPostgreSqlDbContext>, AddStore<PacedCallsMySqlDbContext>)();
        return services.AddPersistenceCore().AddPacedCallRules().AddEfModuleMigrations<PacedCallsDbContext>(provider);

        void AddStore<TContext>() where TContext : PacedCallsDbContext
        {
            services.AddDbContextFactory<TContext>((host, options) =>
                Binding.Apply(options, host, provider, connectionString, connectionName, schema), ServiceLifetime.Scoped);
            services.AddScoped<PacedCallsDbContext>(host => host.GetRequiredService<TContext>());
            services.AddScoped<IPacedCallStore, EfPacedCallStore<TContext>>();
            services.AddScoped<IPacedCallBacklog, EfPacedCallBacklog<TContext>>();
        }
    }
}
