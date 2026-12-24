using System.Net;
using System.Text.Json;
using CShells.AspNetCore.Features;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Api;
using Elsa.Foundation.Identity.Api.Extensions;
using Elsa.Foundation.Identity.AspNetCoreIdentity;
using Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore.DependencyInjection;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore;
using Elsa.Foundation.Identity.Persistence.EntityFrameworkCore.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.Foundation.Identity.Tests.Api;

/// <summary>
/// The sign-in a matching Studio performs against the Core Server (#6619): with the local ASP.NET Core Identity
/// provider as default, Studio reads <c>/_elsa/identity/bootstrap</c> to discover it, challenges its login page, then
/// reads <c>/_elsa/identity/session</c>. The host composes exactly the identity features the Core profile enables
/// (Abstractions, the Identity API, ASP.NET Core Identity with its EF Core stores and IAM) and no token issuer, so the
/// endpoints are the ones the Core Server smoke reads in the producer's artifact qualification.
/// </summary>
[Collection(FastEndpointsHostCollection.Name)]
public sealed class CoreSignInBootstrapTests : IAsyncLifetime
{
    private IHost _host = null!;

    public async Task InitializeAsync()
    {
        var databaseSuffix = Guid.NewGuid().ToString("n");

        _host = new HostBuilder()
            .UseEnvironment(Environments.Development)
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services.AddElsaEndpoints();
                    services.AddLogging();
                    services.AddRouting();
                    services.AddAuthorization();

                    services.AddFoundationAspNetCoreIdentityEntityFrameworkCore(
                        new IdentityIamEntityFrameworkCoreOptions
                        {
                            Provider = "Sqlite",
                            ConnectionString = $"Data Source={Path.Join(Path.GetTempPath(), $"elsa-core-signin-{databaseSuffix}.db")};Pooling=False"
                        },
                        TestAdmin.SeedOptions(),
                        isDevelopmentOrDemo: true);
                    // Core's shell sets FoundationIdentityAspNetCoreIdentity.IsDefault, so bootstrap advertises the local provider.
                    services.Configure<AspNetCoreIdentityOptions>(options => options.IsDefault = true);
                    services.AddFoundationIdentityApi();
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints =>
                    {
                        ((IWebShellFeature)new FoundationIdentityApiFeature()).MapEndpoints(endpoints, null);
                        ((IWebShellFeature)new AspNetCoreIdentityFeature()).MapEndpoints(endpoints, null);
                    });
                });
            })
            .Build();

        await using (var scope = _host.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IdentityIamDbContext>().Database.EnsureCreatedAsync();

        await _host.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }

    [Fact]
    public async Task Bootstrap_discovers_the_local_provider_with_the_login_page_as_its_challenge()
    {
        var client = _host.GetTestClient();

        using var response = await client.GetAsync("/_elsa/identity/bootstrap");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var provider = Assert.Single(document.RootElement.GetProperty("providers").EnumerateArray());
        Assert.Equal("aspnetcore-identity", provider.GetProperty("id").GetString());
        Assert.Equal("password", provider.GetProperty("kind").GetString());
        Assert.True(provider.GetProperty("enabled").GetBoolean());
        Assert.True(provider.GetProperty("isDefault").GetBoolean());
        var challenge = provider.GetProperty("challenge");
        Assert.Equal("/_elsa/identity/login", challenge.GetProperty("url").GetString());
        Assert.Equal("GET", challenge.GetProperty("method").GetString());

        // The challenge target is the login page Studio sends the browser to.
        using var login = await client.GetAsync(challenge.GetProperty("url").GetString());
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    [Fact]
    public async Task Session_is_anonymous_until_the_login_and_authenticated_after_it()
    {
        var client = _host.GetTestClient();
        Assert.Equal("anonymous", await ReadSessionStatusAsync(client));

        await LoginTestHelper.LoginAsync(client);

        Assert.Equal("authenticated", await ReadSessionStatusAsync(client));
    }

    private static async Task<string?> ReadSessionStatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/_elsa/identity/session");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("status").GetString();
    }
}
