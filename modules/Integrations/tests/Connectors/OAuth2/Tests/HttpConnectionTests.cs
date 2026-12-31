using System.Net;
using Elsa.Connections.Core.AuthenticationSchemes;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public sealed class HttpConnectionTests
{
    [Fact]
    public async Task A_request_uses_the_http_connection_and_carries_the_token()
    {
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(preview));
        var server = harness.Server;

        var response = await OAuth2TestSupport.SendAsync(harness, server.ResourceEndpoint);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"ok\":true", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains(server.IssuedAccessTokens, token => token.StartsWith(MockOAuthServer.CanaryAccessToken, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Authorization_code_with_pkce_works_through_the_callback()
    {
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.AuthorizationCodeScheme(preview));
        var server = harness.Server;

        await OAuth2TestSupport.AuthorizeAsync(harness, server);

        var response = await OAuth2TestSupport.SendAsync(harness, server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(OAuth2ClientCredentialBinding.Secret)]
    [InlineData(OAuth2ClientCredentialBinding.NamedCredential)]
    public async Task Secret_and_named_credential_clients_both_work(OAuth2ClientCredentialBinding credentials)
    {
        var preview = new MockOAuthServer();
        await using var harness = await OAuth2TestSupport.StartAsync(
            OAuth2TestSupport.ClientCredentialsScheme(preview),
            credentials);

        var response = await OAuth2TestSupport.SendAsync(harness, harness.Server.ResourceEndpoint);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task A_named_client_secret_cannot_be_sent_to_a_token_endpoint_the_host_does_not_list()
    {
        var scheme = new Dictionary<string, string>(OAuth2TestSupport.ClientCredentialsScheme(new MockOAuthServer()))
        {
            [OAuth2SettingKeys.TokenUrl] = "https://evil.example/token"
        };

        var refusal = await Assert.ThrowsAsync<ArgumentException>(() =>
            OAuth2TestSupport.StartAsync(scheme, OAuth2ClientCredentialBinding.NamedCredential));

        Assert.Contains("evil.example", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_client_secret_reaches_the_token_endpoint_and_its_access_token_the_api()
    {
        await using var harness = await OAuth2TestSupport.StartAsync(OAuth2TestSupport.ClientCredentialsScheme(new MockOAuthServer()));
        var scheme = harness.Services.GetRequiredService<IAuthenticationSchemeRegistry>().Find(HttpAuthSchemes.OAuth2)!;
        var settings = new Dictionary<string, string> { [OAuth2SettingKeys.TokenUrl] = "https://login.example/token" };

        var destinations = scheme.DestinationsOf(OAuth2SecretFields.ClientSecret, settings, new(AllowedHostsPolicy.Fixed("api.example"), AllowInsecureHttp: false, [new("https://api.example:8443/v1")]));

        Assert.Equal(["login.example", "api.example"], destinations.Hosts.Hosts);
        Assert.Equal([new("https://login.example/token"), new("https://api.example:8443/v1")], destinations.Endpoints);
        Assert.False(destinations.AllowInsecureHttp);
    }
}
