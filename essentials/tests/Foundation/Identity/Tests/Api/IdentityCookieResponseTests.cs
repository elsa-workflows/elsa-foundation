using System.Net;
using Elsa.Foundation.Identity.AspNetCoreIdentity;

namespace Elsa.Foundation.Identity.Tests.Api;

/// <summary>What a browser with Elsa's sign-in cookie gets back when a route refuses it.</summary>
[Collection(FastEndpointsHostCollection.Name)]
public sealed class IdentityCookieResponseTests : IAsyncLifetime
{
    private TokenEndpointFixture _fixture = null!;

    public async Task InitializeAsync() => _fixture = await TokenEndpointFixture.StartAsync();

    public async Task DisposeAsync() => await _fixture.DisposeAsync();

    [Fact]
    public async Task A_signed_in_caller_without_permission_gets_403()
    {
        var client = _fixture.Client;
        await LoginTestHelper.LoginAsync(client);

        var response = await client.GetAsync("/denied");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task A_caller_whose_cookie_is_no_longer_valid_gets_401()
    {
        var client = _fixture.Client;
        client.DefaultRequestHeaders.Add("Cookie", $"{AspNetCoreIdentityDefaults.CookieScheme}=expired");

        var response = await client.GetAsync("/protected");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
    }

    [Fact]
    public async Task Starting_a_sign_in_leads_to_the_login_page_and_back()
    {
        var response = await _fixture.Client.GetAsync("/_elsa/identity/challenge/aspnetcore-identity?returnUrl=%2Fstudio");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/_elsa/identity/login?ReturnUrl=%2Fstudio", response.Headers.Location?.PathAndQuery);
    }
}
