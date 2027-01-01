using Elsa.Connections.AzureIdentity;
using Elsa.Connections.Core;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.Core.Resolution;
using Elsa.Connections.Core.Types;
using Elsa.Connections.Workflows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class ConnectionConfigurationTests
{
    [Fact]
    public async Task Core_alone_can_create_and_resolve_a_connection_with_a_named_credential()
    {
        using var settings = Settings("configured-token");
        var services = CreateServices();
        services.AddElsaConnections(settings);

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        await using var scope = provider.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<IConnectionManager>();
        var resolver = scope.ServiceProvider.GetRequiredService<IConnectionResolver>();

        await manager.CreateAsync("tenant-a", new CreateConnectionRequest
        {
            Name = "orders",
            Settings = { [HttpConnectionSettingKeys.AllowedHosts] = "orders.example" },
            SecretFields =
            {
                [HttpConnectionSecretFields.Token] = new()
                {
                    SourceKind = ConnectionCredentialSourceKinds.NamedCredential,
                    NamedCredentialName = "orders"
                }
            }
        });

        await using var connection = await resolver.ResolveAsync(new ConnectionResolveRequest { TenantId = "tenant-a", Name = "orders" });
        var token = await connection.GetSensitiveAsync(HttpConnectionSecretFields.Token);
        Assert.Equal("configured-token", token.Reveal());
        Assert.Same(typeof(IConnectionManager).Assembly, typeof(ConnectionsServiceCollectionExtensions).Assembly);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Named_credentials_use_the_host_settings_regardless_of_workflow_registration_order(bool workflowsFirst)
    {
        using var configuration = Settings("configured-token");
        var services = CreateServices();
        if (workflowsFirst)
            services.AddConnectionsWorkflows();
        services.AddElsaConnections(configuration);
        if (!workflowsFirst)
            services.AddConnectionsWorkflows();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var source = NamedCredentialSource(scope);
        var token = await source.ResolveAsync(Request("tenant-a"));

        Assert.Equal("configured-token", token.Reveal());
        Assert.Throws<ConnectionUnavailableException>(() => source.EnsureAllowed(Request("tenant-b")));
    }

    [Fact]
    public async Task Connections_keeps_the_existing_host_configuration()
    {
        using var host = Settings("host-token");
        using var settings = Settings("other-token");
        var services = CreateServices();
        services.AddSingleton<IConfiguration>(host);
        services.AddElsaConnections(settings);

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var token = await NamedCredentialSource(scope).ResolveAsync(Request("tenant-a"));

        Assert.Equal("host-token", token.Reveal());
        Assert.Same(host, Assert.Single(provider.GetServices<IConfiguration>()));
    }

    [Fact]
    public async Task An_unconfigured_host_refuses_named_credentials_without_installing_a_global_configuration()
    {
        var services = CreateServices();
        services.AddElsaConnections();
        services.AddAzureNamedCredentials();

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var source = NamedCredentialSource(scope);
        Assert.Throws<ConnectionUnavailableException>(() => source.EnsureAllowed(Request("tenant-a")));
        var sources = provider.GetRequiredService<IAccessTokenSourceRegistry>();
        foreach (var kind in new[] { "configuration", "azure" })
        {
            var tokenSource = sources.Find(kind);
            Assert.NotNull(tokenSource);
            await Assert.ThrowsAsync<InvalidOperationException>(() => tokenSource.GetTokenAsync(new("orders")).AsTask());
        }

        Assert.Null(provider.GetService<IConfiguration>());
    }

    [Fact]
    public void Explicit_options_override_application_settings_registered_later()
    {
        using var settings = new ConfigurationManager { ["Elsa:Connections:PublicBaseUrl"] = "https://default.example" };
        var services = new ServiceCollection();
        services.Configure<ConnectionsOptions>(options => options.PublicBaseUrl = "https://app.example");
        services.AddElsaConnections(settings);

        using var provider = services.BuildServiceProvider();
        Assert.Equal("https://app.example", provider.GetRequiredService<IOptions<ConnectionsOptions>>().Value.PublicBaseUrl);
    }

    [Fact]
    public void Repeated_registration_accepts_the_same_settings_and_rejects_competing_selections()
    {
        using var settings = Settings("first");
        using var other = Settings("second");
        var services = new ServiceCollection();
        services.AddElsaConnections(settings);
        services.AddElsaConnections(settings);

        Assert.Throws<InvalidOperationException>(() => services.AddElsaConnections(other));
    }

    [Fact]
    public void The_registry_reports_all_duplicate_scheme_names_ignoring_case()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => new AuthenticationSchemeRegistry(
            [new Scheme("Token"), new Scheme("Key"), new Scheme("KEY"), new Scheme("token")]));

        Assert.Contains("Token, Key", exception.Message);
    }

    [Fact]
    public void Scheme_lookup_ignores_case_and_keeps_registration_order()
    {
        var token = new Scheme("Token");
        var key = new Scheme("Key");
        var registry = new AuthenticationSchemeRegistry([token, key]);

        Assert.Same(key, registry.Find("KEY"));
        Assert.Null(registry.Find("unknown"));
        Assert.Equal([token, key], registry.List());
    }

    private sealed class Scheme(string name) : IAuthenticationSchemeProvider
    {
        public AuthSchemeDescriptor Descriptor { get; } = new(name, name, [], false, false, false, false);
    }

    private static ServiceCollection CreateServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        return services;
    }

    private static ConfigurationManager Settings(string token) => new()
    {
        ["Elsa:Credentials:orders:Token"] = token,
        ["Elsa:Credentials:orders:AllowedHosts:0"] = "orders.example",
        ["Elsa:Credentials:orders:Tenants:0"] = "tenant-a"
    };

    private static IConnectionCredentialSource NamedCredentialSource(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<IConnectionCredentialSourceRegistry>()
            .Get(ConnectionCredentialSourceKinds.NamedCredential);

    private static ConnectionCredentialRequest Request(string tenantId) => new()
    {
        TenantId = tenantId,
        ConnectionName = "orders",
        FieldName = "token",
        SourceKind = ConnectionCredentialSourceKinds.NamedCredential,
        NamedCredentialName = "orders",
        Destinations = new(AllowedHostsPolicy.Fixed("orders.example"), false, [])
    };
}
