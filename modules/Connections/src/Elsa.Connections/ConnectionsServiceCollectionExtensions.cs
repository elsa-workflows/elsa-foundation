using Elsa.Connections.AuthenticationSchemes;
using Elsa.Connections.Authorization;
using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Credentials;
using Elsa.Connections.Expressions;
using Elsa.Connections.Http;
using Elsa.Connections.Management;
using Elsa.Connections.Management.Create;
using Elsa.Connections.Management.Delete;
using Elsa.Connections.Management.Get;
using Elsa.Connections.Management.List;
using Elsa.Connections.Management.Revoke;
using Elsa.Connections.Management.Test;
using Elsa.Connections.Management.Update;
using Elsa.Connections.NamedCredentials;
using Elsa.Connections.Persistence;
using Elsa.Connections.Resolution;
using Elsa.Connections.Types;
using Elsa.Expressions.Core.Contracts;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Primitives;

namespace Elsa.Connections;

public static class ConnectionsServiceCollectionExtensions
{
    public static IServiceCollection AddConnections(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddOptions<ConnectionsOptions>();
        services.AddOptions<WritableSecretStoreOptions>();
        if (configuration is not null)
        {
            var section = configuration.GetSection(ConnectionsOptions.SectionName);
            services.Configure<ConnectionsOptions>(options => options.PublicBaseUrl = section[nameof(ConnectionsOptions.PublicBaseUrl)]);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IConfiguration>(_ => configuration ?? EmptyConfiguration.Instance);
        services.TryAddSingleton<IConnectionRepository, InMemoryConnectionRepository>();
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(ConnectionSecrets)))
            services.AddManagedSecrets(ConnectionSecrets.Prefix, ConnectionsPermissions.Manage, ConnectionsPermissions.BindSecret,
                credentials => new ConnectionSecrets(credentials));
        services.TryAddScoped<CredentialSources>();
        services.TryAddScoped<OwnedSecrets>();
        services.TryAddSingleton<NamedCredentialLimits>();
        services.TryAddScoped<ReplacedCredentials>();
        services.TryAddScoped<CreateConnection>();
        services.TryAddScoped<GetConnection>();
        services.TryAddScoped<ListConnections>();
        services.TryAddScoped<UpdateConnection>();
        services.TryAddScoped<TestConnection>();
        services.TryAddScoped<RevokeConnection>();
        services.TryAddScoped<DeleteConnection>();
        services.TryAddScoped<IConnectionManager, ConnectionManager>();
        services.TryAddScoped<IConnectionResolver, DefaultConnectionResolver>();
        services.TryAddSingleton<IConnectionTypeRegistry, ConnectionTypeRegistry>();
        services.TryAddSingleton<IAuthenticationSchemeRegistry, AuthenticationSchemeRegistry>();
        services.TryAddScoped<IConnectionCredentialSourceRegistry, ConnectionCredentialSourceRegistry>();
        services.TryAddSingleton<IAccessTokenSourceRegistry, AccessTokenSourceRegistry>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConnectionTypeProvider, HttpConnectionTypeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthenticationSchemeProvider, ApiKeySchemeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthenticationSchemeProvider, BasicSchemeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAuthenticationSchemeProvider, BearerSchemeProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpRequestAuthenticator, ApiKeyHttpRequestAuthenticator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpRequestAuthenticator, BasicHttpRequestAuthenticator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpRequestAuthenticator, BearerHttpRequestAuthenticator>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IConnectionCredentialSource, SecretConnectionCredentialSource>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IConnectionCredentialSource, NamedCredentialConnectionCredentialSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAccessTokenSource, ConfigurationAccessTokenSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IExpressionDescriptorProvider, ConnectionExpressionDescriptorProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IVariableTypeDescriptorProvider, ConnectionTypeDescriptorProvider>());
        services.TryAddScoped<IConnectionPermissionGate, NullConnectionPermissionGate>();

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
