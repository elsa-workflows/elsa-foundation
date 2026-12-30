using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Resolution;
using Elsa.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Connections.Tests;

/// <summary>A named credential belongs to the host, so the host's settings decide where it goes and who uses it.</summary>
public sealed class NamedCredentialLimitsTests : IAsyncDisposable
{
    private const string Tenant = "tenant-a";

    private readonly IConfigurationRoot _settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Elsa:Credentials:orders-api:Token"] = "made-up-token"
    }).Build();
    private readonly RecordingLogger _log = new();
    private readonly ServiceProvider _provider;
    private readonly AsyncServiceScope _scope;

    public NamedCredentialLimitsTests()
    {
        _provider = ConnectionsTestComposition.CreateProvider(_settings, configure: services =>
        {
            // The composition copies the settings, and these tests change them later.
            services.AddSingleton<IConfiguration>(_settings);
            services.AddLogging(logging => logging.AddProvider(new ConnectionsLoggerProvider(_log)));
        });
        _scope = _provider.CreateAsyncScope();
    }

    [Fact]
    public async Task A_credential_without_a_list_of_hosts_is_refused()
    {
        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => CreateAsync("orders.example"));

        Assert.Contains("lists no AllowedHosts", refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("orders.example, evil.example")]
    [InlineData("*.example")]
    public async Task A_connection_that_reaches_another_host_is_refused(string connectionHosts)
    {
        Set("AllowedHosts:0", "orders.example");

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() => CreateAsync(connectionHosts));

        Assert.Contains("may not be sent to every host", refusal.Message, StringComparison.Ordinal);
        Assert.Null(await Manager.FindAsync(Tenant, "orders"));
    }

    [Fact]
    public async Task A_connection_cannot_be_moved_to_another_host()
    {
        Set("AllowedHosts:0", "orders.example");
        await CreateAsync("orders.example");

        await Assert.ThrowsAsync<ArgumentException>(() => new ConnectionOperations(_scope.ServiceProvider).UpdateAsync(Tenant, "orders", new()
        {
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "evil.example" }
        }).AsTask());

        Assert.Equal("made-up-token", await ResolveAsync());
    }

    [Fact]
    public async Task Plain_http_needs_the_consent_of_the_host()
    {
        Set("AllowedHosts:0", "orders.example");
        await Assert.ThrowsAsync<ArgumentException>(() => CreateAsync("orders.example", insecure: true));

        Set("AllowInsecureHttp", "true");
        await CreateAsync("orders.example", insecure: true);

        Assert.Equal("made-up-token", await ResolveAsync());
    }

    [Theory]
    [InlineData("Tenants:0", "tenant-a", true)]
    [InlineData("Tenants:0", "tenant-b", false)]
    [InlineData("Tenants", "", false)] // An empty list.
    public async Task Only_a_listed_tenant_may_use_the_credential(string key, string value, bool allowed)
    {
        Set("AllowedHosts:0", "orders.example");
        Set(key, value);

        var refusal = await Record.ExceptionAsync(() => CreateAsync("orders.example"));

        Assert.Equal(allowed ? null : typeof(ArgumentException), refusal?.GetType());
    }

    [Fact]
    public async Task A_stored_connection_loses_the_credential_when_the_host_withdraws_it()
    {
        Set("AllowedHosts:0", "orders.example");
        await CreateAsync("orders.example");
        Set("AllowedHosts:0", "other.example");

        await Assert.ThrowsAsync<ConnectionUnavailableException>(ResolveAsync);

        Assert.Contains(_log.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("orders-api"));
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _provider.DisposeAsync();
    }

    private IConnectionManager Manager => _scope.ServiceProvider.GetRequiredService<IConnectionManager>();

    private void Set(string key, string value) => _settings[$"Elsa:Credentials:orders-api:{key}"] = value;

    private Task CreateAsync(string hosts, bool insecure = false) => Manager.CreateAsync(Tenant, new()
    {
        Name = "orders",
        AuthScheme = HttpAuthSchemes.Bearer,
        Settings = new Dictionary<string, string>
        {
            [HttpConnectionSettingKeys.AllowedHosts] = hosts,
            [HttpConnectionSettingKeys.AllowInsecureHttp] = insecure.ToString()
        },
        SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
        {
            [HttpConnectionSecretFields.Token] = new() { SourceKind = ConnectionCredentialSourceKinds.NamedCredential, NamedCredentialName = "orders-api" }
        }
    }).AsTask();

    private async Task<string> ResolveAsync()
    {
        await using var connection = await _scope.ServiceProvider.GetRequiredService<IConnectionResolver>()
            .ResolveAsync(new() { TenantId = Tenant, Name = "orders" });
        return (await connection.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal();
    }
}
