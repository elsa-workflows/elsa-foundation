using System.Net;
using System.Text.Json.Nodes;
using Elsa.Connections.Core;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.NamedCredentials;
using Elsa.Connections.Core.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public sealed class StoredGrantLimitsTests
{
    private const string Tenant = OAuth2TestSupport.TenantId;
    private const string Name = OAuth2TestSupport.ConnectionName;

    [Theory]
    [InlineData(HttpConnectionSettingKeys.AllowedHosts, "oauth.test, other.test")]
    [InlineData(HttpConnectionSettingKeys.AllowInsecureHttp, "true")]
    [InlineData(HttpConnectionSettingKeys.BaseUrl, "https://oauth.test:8443/")]
    [InlineData(OAuth2SettingKeys.TokenUrl, "https://oauth.test/other-token")]
    [InlineData(OAuth2SettingKeys.ClientId, "other-client")]
    [InlineData(OAuth2SettingKeys.Scopes, "admin")]
    [InlineData(OAuth2SettingKeys.GrantType, "custom")]
    public async Task A_grant_is_not_used_after_the_connection_changes_what_it_was_issued_for(string setting, string value)
    {
        await using var harness = await StartInteractiveAsync();
        await EditAsync(harness, document => document.Definition.Settings[setting] = value);

        await AssertNeedsAuthorizationAsync(harness);
    }

    [Fact]
    public async Task A_grant_is_not_used_after_the_client_secret_comes_from_elsewhere()
    {
        await using var harness = await StartInteractiveAsync();
        await EditAsync(harness, document => document.Definition.SecretFields[OAuth2SecretFields.ClientSecret].SecretName = "another-secret");

        await AssertNeedsAuthorizationAsync(harness);
    }

    [Fact]
    public async Task A_grant_from_before_this_check_is_not_used()
    {
        await using var harness = await StartInteractiveAsync();
        await using (var connection = await OAuth2TestSupport.ResolveAsync(harness))
        {
            var stored = await harness.Services.GetRequiredService<OAuth2Credentials>().OpenGrantAsync(connection, default);
            var grant = JsonNode.Parse(stored.Value!)!.AsObject();
            Assert.True(grant.Remove("issued_for"));
            await stored.CompleteAsync(grant.ToJsonString());
        }

        await AssertNeedsAuthorizationAsync(harness);
    }

    [Fact]
    public async Task Changes_that_do_not_affect_the_grant_keep_it()
    {
        await using var harness = await StartInteractiveAsync();
        await EditAsync(harness, document =>
        {
            document.Definition.DisplayName = "Renamed";
            document.Definition.Settings[HttpConnectionSettingKeys.AllowedHosts] = " OAUTH.test ";
            document.Definition.Settings[OAuth2SettingKeys.ScopesUrl] = "https://oauth.test/other-scopes";
        });

        using var response = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, harness.Server.TokenRequestCount);
    }

    [Fact]
    public async Task Client_credentials_get_a_new_grant_after_a_change()
    {
        using var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(preview));
        await SendOkAsync(harness);
        await EditAsync(harness, document => document.Definition.Settings[OAuth2SettingKeys.Scopes] = "write");

        await SendOkAsync(harness);
        await SendOkAsync(harness);

        Assert.Equal(2, harness.Server.TokenRequestCount);
        Assert.Equal("write", harness.Server.LastTokenForm["scope"]);
    }

    [Fact]
    public async Task Client_credentials_do_not_refresh_the_grant_of_a_person()
    {
        await using var harness = await StartInteractiveAsync();
        await EditAsync(harness, document => document.Definition.Settings[OAuth2SettingKeys.GrantType] = OAuth2GrantTypes.ClientCredentials);

        await SendOkAsync(harness);

        Assert.Equal("client_credentials", harness.Server.LastTokenForm["grant_type"]);
    }

    [Theory]
    [InlineData(NamedCredentialOptionKeys.AllowedHosts)]
    [InlineData(NamedCredentialOptionKeys.Tenants)]
    public async Task A_stored_grant_is_refused_once_the_host_withdraws_the_named_credential(string limit)
    {
        using var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.ClientCredentialsScheme(preview), OAuth2ClientCredentialBinding.NamedCredential);
        await SendOkAsync(harness);
        var requests = harness.Server.RequestCount;
        harness.Services.GetRequiredService<IConfiguration>()[
            $"{NamedCredentialOptionKeys.SectionName}:{OAuth2TestSupport.NamedCredentialName}:{limit}:0"] = "elsewhere";

        await Assert.ThrowsAsync<ConnectionUnavailableException>(() => OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint));

        Assert.Equal(requests, harness.Server.RequestCount);
    }

    [Fact]
    public async Task Deleting_a_connection_deletes_its_grant_so_a_new_one_with_its_name_starts_afresh()
    {
        using var preview = new MockOAuthServer();
        var scheme = OAuth2TestSupport.ClientCredentialsScheme(preview);
        await using var harness = await OAuth2TestSupport.StartAsync(scheme);
        await SendOkAsync(harness);
        var connections = harness.Services.GetRequiredService<IConnectionManager>();

        Assert.True(await connections.DeleteAsync(Tenant, Name));

        Assert.Null(await FindGrantAsync(harness));
        await connections.CreateAsync(Tenant, new CreateConnectionRequest
        {
            Name = Name,
            AuthScheme = HttpAuthSchemes.OAuth2,
            Settings = new Dictionary<string, string>(scheme) { [HttpConnectionSettingKeys.AllowedHosts] = "oauth.test" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [OAuth2SecretFields.ClientSecret] = new() { ExistingSecretName = "oauth2-client-secret" }
            }
        });
        await SendOkAsync(harness);
        Assert.Equal(2, harness.Server.TokenRequestCount);
    }

    [Fact]
    public async Task Deleting_a_connection_also_deletes_a_grant_that_a_run_stores_meanwhile()
    {
        using var preview = new MockOAuthServer();
        RunBeforeDelete repository = null!;
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(preview),
            configureServices: services =>
            {
                var inner = services.Last(service => service.ServiceType == typeof(IConnectionRepository));
                services.AddSingleton<IConnectionRepository>(provider =>
                    repository = new RunBeforeDelete((IConnectionRepository)ActivatorUtilities.CreateInstance(provider, inner.ImplementationType!)));
            });
        repository.Run = () => SendOkAsync(harness);

        Assert.True(await harness.Services.GetRequiredService<IConnectionManager>().DeleteAsync(Tenant, Name));

        Assert.Equal(1, harness.Server.TokenRequestCount);
        Assert.Null(await FindGrantAsync(harness));
        Assert.Null(await repository.FindAsync(Tenant, Name));
    }

    private static async Task<OAuth2Harness> StartInteractiveAsync()
    {
        using var preview = new MockOAuthServer();
        var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.AuthorizationCodeScheme(preview));
        await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);
        return harness;
    }

    private static async Task AssertNeedsAuthorizationAsync(OAuth2Harness harness)
    {
        var requests = harness.Server.RequestCount;
        await Assert.ThrowsAsync<ConnectionUnavailableException>(() => OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint));
        var document = await harness.Services.GetRequiredService<IConnectionRepository>().FindAsync(Tenant, Name);
        Assert.Equal(ConnectionStatuses.NeedsAuthorization, document!.State.Status);
        Assert.Equal(requests, harness.Server.RequestCount);
    }

    private static async Task SendOkAsync(OAuth2Harness harness)
    {
        using var response = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task EditAsync(OAuth2Harness harness, Action<ConnectionDocument> edit)
    {
        var repository = harness.Services.GetRequiredService<IConnectionRepository>();
        var document = await repository.FindAsync(Tenant, Name);
        edit(document!);
        await repository.SaveAsync(document!);
    }

    private static async Task<object?> FindGrantAsync(OAuth2Harness harness) =>
        await harness.Secrets.FindAsync(Tenant, OAuth2SecretKeys.Grant(Name));

    private sealed class RunBeforeDelete(IConnectionRepository inner) : IConnectionRepository
    {
        public Func<Task>? Run { get; set; }

        public async ValueTask<bool> DeleteAsync(string tenantId, string name, int expectedVersion, CancellationToken cancellationToken = default)
        {
            var run = Run;
            Run = null;
            if (run is not null)
                await run();
            return await inner.DeleteAsync(tenantId, name, expectedVersion, cancellationToken);
        }

        public ValueTask<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(tenantId, name, cancellationToken);

        public ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) =>
            inner.FindAsync(tenantId, name, cancellationToken);

        public ValueTask<bool> IsSecretReferencedAsync(string tenantId, string secretName, string? excludedConnectionName = null, CancellationToken cancellationToken = default) =>
            inner.IsSecretReferencedAsync(tenantId, secretName, excludedConnectionName, cancellationToken);

        public ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default) =>
            inner.ListAsync(tenantId, query, cancellationToken);

        public ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default) => inner.SaveAsync(document, cancellationToken);

        public ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default) => inner.TryAddAsync(document, cancellationToken);
    }
}
