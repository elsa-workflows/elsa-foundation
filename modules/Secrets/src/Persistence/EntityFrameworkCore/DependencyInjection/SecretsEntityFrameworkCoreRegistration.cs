using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.DependencyInjection;

public static class SecretsEntityFrameworkCoreRegistration
{
    private const string RecordStoreBackendName = "entity-framework";
    private static readonly EfModuleBinding Binding = EfModuleBinding.For(typeof(SecretsDbContext));

    public static IServiceCollection AddSecretsEntityFrameworkCore(
        this IServiceCollection services,
        SecretsEntityFrameworkCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        var addContext = Binding.Select<Action<IServiceCollection, SecretsEntityFrameworkCoreOptions>>(
            options.Provider,
            AddContext<SecretsSqliteDbContext>,
            AddContext<SecretsSqlServerDbContext>,
            AddContext<SecretsPostgreSqlDbContext>,
            AddContext<SecretsMySqlDbContext>);

        services.AddSingleton(options);
        SelectSecretRecordStoreBackend(services, RecordStoreBackendName);
        services.RemoveAll<ISecretRecordStore>();
        addContext(services, options);

        services.AddScoped<ISecretRecordStore>(sp => new EfSecretRecordStore(sp.GetRequiredService<SecretsDbContext>()));
        // The migrator every EF module uses. Its policy is the host-wide
        // Elsa:Persistence:EntityFramework:Migrate:Policy, not a Secrets-only setting.
        services.AddEfModuleMigrations<SecretsDbContext>(options.Provider);
        return services;
    }

    private static void AddContext<TContext>(IServiceCollection services, SecretsEntityFrameworkCoreOptions options)
        where TContext : SecretsDbContext
    {
        Binding.AddContext<TContext>(services, options.Pooling, (provider, builder) =>
            Binding.Apply(builder, provider, options.Provider, options.ConnectionString, options.ConnectionName, options.Schema));
        services.AddScoped<SecretsDbContext>(provider => provider.GetRequiredService<TContext>());
    }

    internal static void SelectSecretRecordStoreBackend(IServiceCollection services, string backend)
    {
        var existing = services
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<SecretRecordStoreBackend>()
            .FirstOrDefault();
        SecretRecordStoreBackend.EnsureCompatible(existing?.Name, backend);
        if (existing is null)
            services.AddSingleton(new SecretRecordStoreBackend(backend));
    }
}

public sealed class SecretsEntityFrameworkCoreOptions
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
