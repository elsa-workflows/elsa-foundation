using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Authorization;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Expressions;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Management.Create;
using Elsa.Connections.Core.Management.Delete;
using Elsa.Connections.Core.Management.Get;
using Elsa.Connections.Core.Management.List;
using Elsa.Connections.Core.Management.Revoke;
using Elsa.Connections.Core.Management.Test;
using Elsa.Connections.Core.Management.Update;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Expressions.Core.Contracts;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Elsa.Connections.Core;

public static class ConnectionsServiceCollectionExtensions
{
    /// <summary>
    /// Registers connection management, resolution and the built-in HTTP connection type for a trusted host.
    /// Hosts acting on behalf of untrusted callers must provide an <see cref="IConnectionPermissionGate"/>.
    /// The Connections API feature supplies its own principal-backed gate.
    /// </summary>
    public static IServiceCollection AddElsaConnections(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.AddOptions<ConnectionsOptions>();
        services.AddOptions<WritableSecretStoreOptions>();
        if (configuration is not null)
        {
            var settings = services.Where(descriptor => !descriptor.IsKeyedService)
                .Select(descriptor => descriptor.ImplementationInstance).OfType<ConnectionSettings>().SingleOrDefault();
            if (settings is null)
            {
                services.TryAddSingleton(configuration);
                // Host options override application settings even when registered before this module.
                services.Insert(0, ServiceDescriptor.Singleton<IConfigureOptions<ConnectionsOptions>>(new ConnectionSettings(configuration)));
            }
            else if (!ReferenceEquals(configuration, settings.Configuration))
                throw new InvalidOperationException("Select one configuration for Connections.");
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IConnectionStore, InMemoryConnectionStore>();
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

    private sealed class ConnectionSettings(IConfiguration configuration) : IConfigureOptions<ConnectionsOptions>
    {
        public IConfiguration Configuration { get; } = configuration;

        public void Configure(ConnectionsOptions options) =>
            options.PublicBaseUrl = Configuration[$"{ConnectionsOptions.SectionName}:{nameof(ConnectionsOptions.PublicBaseUrl)}"];
    }
}
