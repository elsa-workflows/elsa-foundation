using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.Core.Extensions;
using Elsa3.Activities.Design.Import.Contracts;
using Elsa3.Activities.Design.Import.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa3.Activities.Design.Import.Persistence.EntityFrameworkCore.DependencyInjection;

/// <summary>Registers the EF Core persistence of the Elsa 3 import.</summary>
public static class Elsa3ImportEntityFrameworkCoreRegistration
{
    private static readonly EfModuleBinding Binding = EfModuleBinding.For(typeof(Elsa3ImportDbContext));

    /// <summary>
    /// Registers the EF Core import store and command. Repeating it with the same options changes nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The EF Core persistence is registered with other options, or the host registered its own import store or command first.
    /// </exception>
    public static IServiceCollection AddElsa3ImportEntityFrameworkCore(
        this IServiceCollection services,
        Elsa3ImportEntityFrameworkCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        var configured = new Elsa3ImportEntityFrameworkCoreOptions
        {
            Provider = EfRelationalProviderBinding.Normalize(options.Provider),
            ConnectionString = options.ConnectionString,
            ConnectionName = options.ConnectionName,
            Schema = options.Schema,
            Pooling = options.Pooling
        };
        var registered = services.Select(descriptor => descriptor.ImplementationInstance).OfType<Elsa3ImportEntityFrameworkCoreOptions>().SingleOrDefault();
        if (registered is not null)
        {
            return SameOptions(registered, configured)
                ? services
                : throw new InvalidOperationException("Elsa 3 import EF persistence is already registered with different options.");
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(IReusableActivityImportOperationStore) || descriptor.ServiceType == typeof(IReusableActivityImportCommand)))
            throw new InvalidOperationException("An Elsa 3 import store or command is already registered; remove it before selecting Entity Framework.");

        var addContext = Binding.Select<Action<IServiceCollection, Elsa3ImportEntityFrameworkCoreOptions>>(
            configured.Provider,
            AddContext<Elsa3ImportSqliteDbContext>,
            AddContext<Elsa3ImportSqlServerDbContext>,
            AddContext<Elsa3ImportPostgreSqlDbContext>,
            AddContext<Elsa3ImportMySqlDbContext>);
        services.AddPersistenceCore();
        services.AddSingleton(configured);
        addContext(services, configured);

        services.AddScoped<IReusableActivityImportOperationStore, EfReusableActivityImportOperationStore>();
        services.AddScoped<Func<(Elsa.Primitives.Contracts.IIdentityGenerator, Elsa.Locking.Core.IDistributedLockProvider)>>(
            provider => () => (provider.GetRequiredService<Elsa.Primitives.Contracts.IIdentityGenerator>(),
                provider.GetRequiredService<Elsa.Locking.Core.IDistributedLockProvider>()));
        services.AddScoped<IReusableActivityImportCommand, EfReusableActivityImportCommand>();
        return services;
    }

    private static bool SameOptions(Elsa3ImportEntityFrameworkCoreOptions left, Elsa3ImportEntityFrameworkCoreOptions right) =>
        (left.Provider, left.ConnectionString, left.ConnectionName, left.Schema, left.Pooling) ==
        (right.Provider, right.ConnectionString, right.ConnectionName, right.Schema, right.Pooling);

    private static void AddContext<TContext>(
        IServiceCollection services,
        Elsa3ImportEntityFrameworkCoreOptions options)
        where TContext : Elsa3ImportDbContext
    {
        Binding.AddContext<TContext>(services, options.Pooling, (provider, builder) =>
            Binding.Apply(builder, provider, options.Provider, options.ConnectionString, options.ConnectionName, options.Schema));
        services.AddScoped<Elsa3ImportDbContext>(provider => provider.GetRequiredService<TContext>());
    }
}

/// <summary>
/// Provider and connection of the Elsa 3 import ledger. They must name the same database as the Activities
/// and Workflows Design EF lanes, because one import commits across all three in a single transaction.
/// </summary>
public sealed class Elsa3ImportEntityFrameworkCoreOptions
{
    public string Provider { get; set; } = "Sqlite";
    public string? ConnectionString { get; set; }
    public string? ConnectionName { get; set; }

    /// <summary>
    /// Optional database schema for this module's tables and its own migrations history table. Falls back to
    /// <see cref="EfSchema.ConfigurationKey"/>, then to the provider's own default. Ignored on SQLite and refused
    /// on MySQL, where a schema is a database.
    /// </summary>
    public string? Schema { get; set; }

    /// <summary>Reuse contexts from a pool instead of constructing one per scope.</summary>
    public bool Pooling { get; set; }
}
