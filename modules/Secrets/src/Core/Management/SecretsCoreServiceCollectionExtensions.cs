using Elsa.Primitives.Contracts;
using Elsa.Primitives.Identity;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Encryption;
using Elsa.Secrets.Core.Management.List;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Scopes;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Elsa.Secrets.Core.Management;

/// <summary>Registers storage, runtime resolution and inventory restrictions without an HTTP or shell host.</summary>
public static class SecretsCoreServiceCollectionExtensions
{
    private static readonly ServiceDescriptor DefaultResolver = ServiceDescriptor.Scoped<ISecretValueResolver, DefaultSecretValueResolver>();

    public static IServiceCollection AddSecretsCore(this IServiceCollection services, IConfiguration? configuration = null)
    {
        if (configuration is not null)
        {
            var registered = services.Where(descriptor => !descriptor.IsKeyedService)
                .Select(descriptor => descriptor.ImplementationInstance).OfType<SecretSettings>().SingleOrDefault();
            if (registered is null)
            {
                services.TryAddSingleton(configuration);
                // Apply application settings before explicit host options, regardless of registration order.
                services.Insert(0, ServiceDescriptor.Singleton<IConfigureOptions<SecretsOptions>>(new SecretSettings(configuration)));
            }
            else if (!ReferenceEquals(configuration, registered.Configuration))
                throw new InvalidOperationException("Select one configuration for Secrets.");
        }

        services.AddOptions<SecretsOptions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<WritableSecretStoreOptions>, WritableStoreSettings>());
        services.TryAddSingleton(TimeProvider.System);
        // Keep the 11-character tombstone independent of the application's default ID format.
        services.TryAddKeyedScoped<IIdentityGenerator>(typeof(Secret), (provider, _) =>
            new ShortIdentityGenerator(provider.GetService<ISystemClock>() ?? new IdentityClock(TimeProvider.System)));
        // Share the in-memory records within one host, never across hosts. A durable provider can replace this store.
        services.TryAddSingleton<ISecretRecordStore, InMemorySecretRecordStore>();
        services.TryAddSingleton<ISecretKeyRing, DefaultSecretKeyRing>();
        services.TryAddSingleton<ISecretValueProtector, DefaultSecretValueProtector>();
        services.TryAddSingleton<ISecretAuditSink, LoggingSecretAuditSink>();
        services.TryAddScoped<ISecretNameValidator, DefaultSecretNameValidator>();
        services.TryAddScoped<SecretAuditTrail>();
        services.TryAddScoped<SecretInventoryScope>();
        services.TryAdd(DefaultResolver);

        services.TryAddSingleton<ISecretStoreRegistry, SecretStoreRegistry>();
        services.TryAddSingleton<SecretScopeRegistry>();
        services.TryAddSingleton<SecretTypeRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretStore, EncryptedSecretStore>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretStore, ConfigurationSecretStore>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretTypeProvider, TextSecretTypeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretTypeProvider, RsaKeySecretTypeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretTypeProvider, X509CertificateSecretTypeProvider>());
        return services;
    }

    /// <summary>Select a scoped runtime resolver. An explicit selection cannot silently replace another one.</summary>
    public static IServiceCollection UseSecretValueResolver<TResolver>(this IServiceCollection services)
        where TResolver : class, ISecretValueResolver
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ISecretValueResolver)
                && !descriptor.IsKeyedService && descriptor != DefaultResolver))
            throw new InvalidOperationException("A secret value resolver was already selected.");

        services.AddSecretsCore();
        return services.Replace(ServiceDescriptor.Scoped<ISecretValueResolver, TResolver>());
    }

    private sealed class SecretSettings(IConfiguration configuration) : IConfigureOptions<SecretsOptions>
    {
        public IConfiguration Configuration { get; } = configuration;

        public void Configure(SecretsOptions options)
        {
            var section = Configuration.GetSection(SecretsOptions.SectionName);
            options.EncryptionKey = section[nameof(SecretsOptions.EncryptionKey)];
            var store = section[nameof(SecretsOptions.DefaultWritableStoreName)];
            if (!string.IsNullOrWhiteSpace(store))
                options.DefaultWritableStoreName = store;
        }
    }

    private sealed class WritableStoreSettings(IOptions<SecretsOptions> secrets) : IConfigureOptions<WritableSecretStoreOptions>
    {
        public void Configure(WritableSecretStoreOptions options) =>
            options.DefaultWritableStoreName = DefaultWritableSecretStore.ResolveName(secrets.Value.DefaultWritableStoreName);
    }

    // A host can simulate dates before the compact ID epoch without changing the allocation clock.
    private sealed class IdentityClock(TimeProvider clock) : ISystemClock
    {
        public DateTimeOffset UtcNow => clock.GetUtcNow();
    }
}
