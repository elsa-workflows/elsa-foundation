using System.Net;
using System.Net.Http.Json;
using CShells.Lifecycle;
using Elsa.Foundation.Identity.Api.Models;
using Elsa.Foundation.Identity.AspNetCoreIdentity;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.Foundation.Identity.ExternalAuthentication;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Elsa.Foundation.Identity.Tests.ManagedOidc;

public sealed class RoleMappingHttpTests : ExternalAuthenticationHttpTestBase
{
    [Fact]
    public async Task A_mapped_role_holds_for_one_short_session_and_is_never_saved()
    {
        var events = new CapturedSecurityEvents();
        await using var host = await StartWithMapping(services => services.AddSingleton<IAuditEventSink>(events));
        using var browser = host.Browser();

        await SignIn(host, browser);
        var session = await Session(browser);
        Assert.Contains("reader", session.Roles);
        Assert.Contains(DefaultIdentityPermissionKeys.IdentityUsersRead, session.Permissions);
        Assert.Equal("reader", events.Items.Last(item => item.Action == "signin.complete").Detail["SessionRoles"]);
        await using (var scope = host.Scope())
            Assert.Empty((await scope.ServiceProvider.GetRequiredService<IUserStore>().FindAsync("default", session.Subject!))!.RoleIds);

        // Once the provider takes the role back, the next sign-in is without it.
        host.Company.Roles = [];
        using (var next = host.Browser())
        {
            await SignIn(host, next);
            Assert.Equal(session.Subject, (await Session(next)).Subject);
            Assert.Empty((await Session(next)).Roles);
        }

        // The tokens carry the role too, also after a refresh, and end with the session.
        var pair = await Pair(browser);
        Assert.Equal(TimeSpan.FromMinutes(30), await SessionLength(host, pair));
        host.Clock.Now += TimeSpan.FromSeconds(30); // The JWT library reads the wall clock, so this step has to stay small.
        using var refresh = await browser.PostAsJsonAsync("_elsa/identity/refresh", new { refreshToken = pair.RefreshToken });
        var rotated = (await refresh.Content.ReadFromJsonAsync<AccessTokenResponse>())!;
        Assert.Equal("reader", new JsonWebToken(rotated.AccessToken).GetClaim(IdentityClaimTypes.SessionRole).Value);
        using (var access = await Bearer(browser, rotated.AccessToken)) Assert.Equal(HttpStatusCode.OK, access.StatusCode);
        host.Clock.Now += TimeSpan.FromMinutes(30);
        using (var access = await Bearer(browser, rotated.AccessToken)) Assert.Equal(HttpStatusCode.Unauthorized, access.StatusCode);
        Assert.Equal("anonymous", (await Session(browser)).Status);
    }

    [Fact]
    public async Task A_shorter_session_of_the_host_wins()
    {
        await using var host = await StartWithMapping();
        host.Services.GetRequiredService<IOptions<AspNetCoreIdentityOptions>>().Value.SessionLifetime = TimeSpan.FromMinutes(10);
        using var browser = host.Browser();

        await SignIn(host, browser);

        Assert.Equal(TimeSpan.FromMinutes(10), await SessionLength(host, await Pair(browser)));
    }

    [Fact]
    public async Task A_connection_that_replaces_the_one_in_the_settings_brings_no_roles()
    {
        await using var host = await StartWithMapping();
        using var administrator = host.Browser(); using var browser = host.Browser();
        await host.LoginAdministrator(administrator);
        host.Options.AllowDeploymentOverrides = true;
        var created = await ManagementChange(host, administrator, new(ConnectionChange.Create, null, host.Options.Connections[0] with { Id = "", Enabled = false }));
        ConnectionRecord stored;
        await using (var scope = host.Scope())
            stored = Assert.Single((await scope.ServiceProvider.GetRequiredService<IConnectionCatalogStore>().ReadAsync()).Records);
        var promoted = await ManagementChange(host, administrator, new(ConnectionChange.PromoteOverride, created.Revision, stored));
        await ManagementChange(host, administrator, new(ConnectionChange.Enable, promoted.Revision, stored));

        await SignIn(host, browser, stored.Id);

        Assert.Equal("authenticated", (await Session(browser)).Status);
        Assert.Empty((await Session(browser)).Roles);
    }

    [Theory]
    [InlineData("RoleIds", "reader")]
    [InlineData("Connection", "unknown")]
    [InlineData("Value", "")]
    [InlineData("RoleId", "administrator")]
    [InlineData("MappedSessionLifetime", "5m")]
    [InlineData("MappedSessionLifetime", "30")]
    public async Task A_setting_that_can_not_work_keeps_the_host_from_starting(string setting, string value)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Map:Connection"] = "company", ["Map:ClaimType"] = "roles", ["Map:Value"] = "Elsa.Reader", ["Map:RoleId"] = "reader"
        };
        await using (var valid = Services(settings)) await Activate(valid);
        if (setting != "MappedSessionLifetime") settings["Map:" + setting] = value;

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var provider = Services(settings, setting == "MappedSessionLifetime" ? value : "00:30:00");
            await Activate(provider);
        });

        static Task Activate(IServiceProvider services) => services.GetServices<IShellInitializer>().Single().InitializeAsync();

        static ServiceProvider Services(Dictionary<string, string?> settings, string lifetime = "00:30:00")
        {
            var services = new ServiceCollection();
            services.AddLogging();
            new ExternalAuthenticationFeature
            {
                Connections = [new() { Key = "company", DisplayName = "Company" }],
                AllowedRoleIds = ["reader"],
                MappedSessionLifetime = lifetime,
                RoleMappings = [new ConfigurationBuilder().AddInMemoryCollection(settings).Build().GetSection("Map")]
            }.ConfigureServices(services);
            return services.BuildServiceProvider();
        }
    }

    private static async Task<HttpHost> StartWithMapping(Action<IServiceCollection>? configure = null)
    {
        var host = await HttpHost.Start(configure);
        host.Options.Connections[0] = host.Options.Connections[0] with { Admission = new() { Type = "jit" } };
        host.Options.RoleMappings =
        [
            new() { Connection = "company", ClaimType = "roles", Value = "Elsa.Reader", RoleId = "reader" },
            new() { Connection = "company", ClaimType = "roles", Value = "Elsa.Reader", RoleId = "no-such-role" }
        ];
        host.Company.Roles = ["Elsa.Reader", "another-application"];
        return host;
    }

    private static async Task SignIn(HttpHost host, HttpClient browser, string? record = null)
    {
        var callback = await host.StartAndAuthorize(browser, record: record);
        using var completed = await browser.GetAsync(callback);
        Assert.Equal(HttpStatusCode.Found, completed.StatusCode);
    }

    private static async Task<TimeSpan> SessionLength(HttpHost host, AccessTokenResponse pair)
    {
        await using var scope = host.Scope();
        var id = new JsonWebToken(pair.AccessToken).GetClaim(IdentityClaimTypes.SessionId).Value;
        var record = (await scope.ServiceProvider.GetRequiredService<IAuthenticationSessionStore>().FindAsync("default", id))!;
        return record.ExpiresAt - record.CreatedAt;
    }
}
