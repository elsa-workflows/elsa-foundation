using System.Net;
using System.Security.Claims;
using Elsa.Connections.Core.OAuth;
using Elsa.Foundation.Identity.Core.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Integrations.Connectors.OAuth2.Tests;

public sealed class HeadlessGrantTests
{
    [Theory]
    [InlineData("acquire", "none")]
    [InlineData("reuse", "none")]
    [InlineData("refresh", "none")]
    [InlineData("acquire", "manage")]
    [InlineData("reuse", "manage")]
    [InlineData("refresh", "manage")]
    [InlineData("acquire", "control")]
    [InlineData("reuse", "control")]
    [InlineData("refresh", "control")]
    public async Task Outbound_requests_use_the_connection_in_a_new_scope(string action, string identity)
    {
        const string tenant = OAuth2TestSupport.TenantId;
        const string name = OAuth2TestSupport.ConnectionName;
        var setup = true;
        using var preview = new MockOAuthServer();
        var scheme = action == "acquire"
            ? OAuth2TestSupport.ClientCredentialsScheme(preview)
            : OAuth2TestSupport.AuthorizationCodeScheme(preview);
        await using var harness = await OAuth2TestSupport.StartAsync(scheme, inlineClientSecret: true,
            principal: () => setup || identity == "control"
                ? OAuth2TestSupport.Principal(PermissionKey.Wildcard)
                : identity == "manage" ? OAuth2TestSupport.Principal("connections:manage") : new ClaimsPrincipal());
        if (action != "acquire")
            await OAuth2TestSupport.AuthorizeAsync(harness, harness.Server);

        var key = OAuth2SecretKeys.Grant(name);
        var before = (await harness.Secrets.FindAsync(tenant, key))?.CurrentVersion ?? 0;
        var previousCalls = harness.Server.TokenRequestCount;
        Assert.Equal(action == "acquire" ? 0 : 1, before);

        setup = false;
        await using var scope = harness.Services.CreateAsyncScope();
        var worker = scope.ServiceProvider;
        Assert.Null(worker.GetRequiredService<IHttpContextAccessor>().HttpContext);
        var claims = worker.GetRequiredService<ClaimsPrincipal>();
        if (identity == "none")
            Assert.Empty(claims.Claims);
        else
            Assert.Equal(identity == "manage" ? "connections:manage" : PermissionKey.Wildcard, claims.FindFirst(IdentityClaimTypes.Permission)?.Value);

        using var response = await OAuth2TestSupport.SendAsync(worker, harness.Server.ResourceEndpoint, refreshCredentials: action == "refresh");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var change = action == "reuse" ? 0 : 1;
        Assert.Equal(change, harness.Server.TokenRequestCount - previousCalls);
        Assert.Equal(before + change, (await harness.Secrets.FindAsync(tenant, key))?.CurrentVersion);
    }
}
