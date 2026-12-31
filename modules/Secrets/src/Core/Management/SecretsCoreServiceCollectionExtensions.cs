using Elsa.Foundation.Identity.Core.Authorization;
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

/// <summary>Registers protected administration, runtime resolution and storage without an HTTP or shell host.</summary>
public static class SecretsCoreServiceCollectionExtensions
{
    private static readonly ServiceDescriptor DefaultResolver = ServiceDescriptor.Scoped<ISecretValueResolver, DefaultSecretValueResolver>();

    private static readonly ServiceDescriptor Administration = ServiceDescriptor.Scoped<ISecretAdministration>(CreateAdministration);
    private static readonly ServiceDescriptor DefaultOperations = ServiceDescriptor.Singleton<OperationsFactory>(CreateDefault);

    private static ISecretOperations CreateDefault(IServiceProvider provider) =>
        ActivatorUtilities.CreateInstance<DefaultSecretOperations>(provider);

    public static IServiceCollection AddSecretsCore(this IServiceCollection services, IConfiguration? configuration = null)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ISecretOperations)
            || descriptor.ServiceType == typeof(ISecretAdministration) && descriptor != Administration))
            throw new InvalidOperationException("Call UseSecretOperations to select the implementation behind protected administration.");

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
        services.TryAdd(DefaultOperations);
        services.TryAddScoped(provider => new SelectedSecretOperations(provider.GetRequiredService<OperationsFactory>()(provider)
            ?? throw new InvalidOperationException("The selected Secrets operations factory returned null.")));
        services.TryAddScoped<SecretEditor>();
        services.TryAddScoped<ManagedSecretExchanges>();
        services.TryAdd(Administration);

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

    /// <summary>Select one implementation behind the authorization boundary. The factory runs once per scope. The host owns the lifetime of its implementation.</summary>
    public static IServiceCollection UseSecretOperations(this IServiceCollection services, Func<IServiceProvider, ISecretOperations> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(OperationsFactory) && descriptor != DefaultOperations))
            throw new InvalidOperationException("Secrets operations were already selected.");

        services.AddSecretsCore();
        return services.Replace(ServiceDescriptor.Singleton<OperationsFactory>(create.Invoke));
    }

    /// <summary>Wrap the default implementation once per scope while retaining the authorization boundary.</summary>
    public static IServiceCollection DecorateDefaultSecretOperations(this IServiceCollection services, Func<ISecretOperations, ISecretOperations> decorate)
    {
        ArgumentNullException.ThrowIfNull(decorate);
        return services.UseSecretOperations(provider => decorate(CreateDefault(provider)));
    }

    /// <summary>
    /// Bind one integration to its name prefix and application permissions at composition time.
    /// Only a trusted runtime integration may own a field without an interactive caller.
    /// Leave runtimeField unset to require application permissions for every ordinary edit.
    /// </summary>
    public static IServiceCollection AddManagedSecrets<TConsumer>(
        this IServiceCollection services, string prefix, string managePermission, string bindPermission,
        Func<ManagedSecrets, TConsumer> create, string? runtimeField = null) where TConsumer : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        var manage = PermissionKey.NormalizeRequirement(managePermission);
        var bind = PermissionKey.NormalizeRequirement(bindPermission);
        ArgumentNullException.ThrowIfNull(create);
        if (prefix.Contains(':'))
            throw new ArgumentException("Select a single credential prefix.", nameof(prefix));
        if (runtimeField is not null && (string.IsNullOrWhiteSpace(runtimeField) || runtimeField.Contains(':')))
            throw new ArgumentException("Select one runtime field.", nameof(runtimeField));

        if (services.Any(descriptor => descriptor.ServiceType == typeof(TConsumer)))
            throw new InvalidOperationException($"A credential integration for {typeof(TConsumer).Name} is already registered.");

        return services.AddSecretsCore().AddScoped(provider => create(new ManagedSecrets(
            prefix, CreateAdministration(provider, manage), CreateAdministration(provider, bind),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ManagedSecretExchanges>(),
            DefaultWritableSecretStore.ResolveName(provider.GetRequiredService<IOptions<WritableSecretStoreOptions>>().Value.DefaultWritableStoreName), runtimeField)));
    }

    private static ISecretAdministration CreateAdministration(IServiceProvider provider) =>
        CreateAdministration(provider, integrationPermission: null);

    private static ISecretAdministration CreateAdministration(IServiceProvider provider, string? integrationPermission)
    {
        var caller = provider.GetServices<ISecretCaller>().ToArray() switch
        {
            [] => null,
            [var current] => current,
            _ => throw new InvalidOperationException("Register only one ISecretCaller for Secrets administration.")
        };
        var policy = new SecretPermissionPolicy(
            provider.GetRequiredService<ISecretNameValidator>(), provider.GetRequiredService<SecretInventoryScope>(), caller, integrationPermission);
        var implementation = provider.GetRequiredService<SelectedSecretOperations>().Implementation;
        return new ProtectedSecretAdministration(implementation, policy);
    }

    internal delegate ISecretOperations OperationsFactory(IServiceProvider provider);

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

internal sealed class SelectedSecretOperations(ISecretOperations implementation)
{
    public ISecretOperations Implementation { get; } = implementation;
}
