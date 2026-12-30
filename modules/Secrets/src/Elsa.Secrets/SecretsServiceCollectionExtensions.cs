using CShells.Lifecycle;
using Elsa.Expressions.Core.Contracts;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Secrets.Auditing;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Auditing;
using Elsa.Secrets.Core.Encryption;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Resolution;
using Elsa.Secrets.Core.Scopes;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Encryption;
using Elsa.Secrets.Expressions;
using Elsa.Secrets.Management;
using Elsa.Secrets.Management.Create;
using Elsa.Secrets.Management.Delete;
using Elsa.Secrets.Management.Get;
using Elsa.Secrets.Management.List;
using Elsa.Secrets.Management.Revoke;
using Elsa.Secrets.Management.Rotate;
using Elsa.Secrets.Management.Test;
using Elsa.Secrets.Management.Update;
using Elsa.Secrets.Naming;
using Elsa.Secrets.Persistence;
using Elsa.Secrets.Resolution;
using Elsa.Secrets.Scopes;
using Elsa.Secrets.Stores;
using Elsa.Secrets.Types;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Elsa.Secrets;

public static class SecretsServiceCollectionExtensions
{
    public static IServiceCollection AddSecrets(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddOptions<SecretsOptions>();
        services.TryAddSingleton<IConfiguration>(_ => configuration ?? EmptyConfiguration.Instance);

        if (configuration is not null)
        {
            var section = configuration.GetSection(SecretsOptions.SectionName);
            services.Configure<SecretsOptions>(options =>
            {
                options.EncryptionKey = section[nameof(SecretsOptions.EncryptionKey)];
                var storeName = section[nameof(SecretsOptions.DefaultWritableStoreName)];
                if (!string.IsNullOrWhiteSpace(storeName))
                    options.DefaultWritableStoreName = storeName;
            });
        }

        services.AddOptions<WritableSecretStoreOptions>()
            .Configure<IOptions<SecretsOptions>>((options, secrets) =>
                options.DefaultWritableStoreName = DefaultWritableSecretStore.ResolveName(secrets.Value.DefaultWritableStoreName));

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ISecretNameValidator, DefaultSecretNameValidator>();
        services.TryAddSingleton<ISecretKeyRing, DefaultSecretKeyRing>();
        services.TryAddSingleton<ISecretValueProtector, DefaultSecretValueProtector>();
        services.TryAddSingleton<ISecretRecordStore, InMemorySecretRecordStore>();
        services.TryAddSingleton<ISecretAuditSink>(sp =>
            new LoggingSecretAuditSink((sp.GetService<ILoggerFactory>() ?? NullLoggerFactory.Instance).CreateLogger<LoggingSecretAuditSink>()));
        services.TryAddSingleton<SecretLifecyclePolicy>();
        services.TryAddSingleton<SecretModelMapper>();
        services.AddHttpContextAccessor();
        services.TryAddSingleton<NormalizedPrincipalValidator>();
        // The operations consume the host-selected record store, which is scoped for durable providers.
        // Keeping them scoped prevents one request from capturing another request's access context.
        services.TryAddScoped<SecretAuditTrail>();
        services.TryAddScoped<SecretEditor>();
        services.TryAddScoped<CreateSecret>();
        services.TryAddScoped<GetSecret>();
        services.TryAddScoped<ListSecrets>();
        services.TryAddScoped<UpdateSecret>();
        services.TryAddScoped<RotateSecret>();
        services.TryAddScoped<RevokeSecret>();
        services.TryAddScoped<DeleteSecret>();
        services.TryAddScoped<TestSecret>();
        services.TryAddScoped<ISecretManager, SecretManager>();
        services.TryAddScoped<ISecretValueResolver, DefaultSecretValueResolver>();
        services.TryAddSingleton<ISecretStoreRegistry, SecretStoreRegistry>();
        services.TryAddSingleton<ISecretScopeRegistry, SecretScopeRegistry>();
        services.TryAddSingleton<ISecretTypeRegistry, SecretTypeRegistry>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretStore, EncryptedSecretStore>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretStore, ConfigurationSecretStore>());
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(DefaultWritableSecretStoreValidator)))
        {
            services.AddSingleton<DefaultWritableSecretStoreValidator>();
            services.AddShellInitializer<DefaultWritableSecretStoreValidator>(LifecyclePhase.Prepare, 0);
            services.AddSingleton<IHostedService>(provider => provider.GetRequiredService<DefaultWritableSecretStoreValidator>());
        }
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretTypeProvider, TextSecretTypeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretTypeProvider, RsaKeySecretTypeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretTypeProvider, X509CertificateSecretTypeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExpressionDescriptorProvider, SecretExpressionDescriptorProvider>());

        return services;
    }

    private sealed class EmptyConfiguration : IConfiguration, IConfigurationSection
    {
        public static readonly EmptyConfiguration Instance = new();

        public string? this[string key]
        {
            get => null;
            set { }
        }

        public string Key => "";
        public string Path => "";
        public string? Value { get; set; }

        public IEnumerable<IConfigurationSection> GetChildren() => [];
        public IChangeToken GetReloadToken() => EmptyChangeToken.Instance;
        public IConfigurationSection GetSection(string key) => this;
    }

    private sealed class EmptyChangeToken : IChangeToken
    {
        public static readonly EmptyChangeToken Instance = new();

        public bool HasChanged => false;
        public bool ActiveChangeCallbacks => false;
        public IDisposable RegisterChangeCallback(Action<object?> callback, object? state) => EmptyDisposable.Instance;
    }

    private sealed class EmptyDisposable : IDisposable
    {
        public static readonly EmptyDisposable Instance = new();

        public void Dispose()
        {
        }
    }
}
