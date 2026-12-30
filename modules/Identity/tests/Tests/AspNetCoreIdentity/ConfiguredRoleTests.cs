using CShells.Lifecycle;
using Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Models;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Foundation.Identity.Tests.OpenIddict;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Elsa.Foundation.Identity.Tests.AspNetCoreIdentity;

/// <summary>Roles in the settings of a host, each test through real shell starts on one database.</summary>
public sealed class ConfiguredRoleTests : IAsyncDisposable
{
    private const string Tenant = "default";
    private const string RoleId = "configured-investigator";
    private readonly OpenIddictIdentityFixture _tokens = new(configureServices: services => services.ReplaceUserTokenEligibility<EveryoneIsActive>());
    private bool _tokensAvailable = true;
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"elsa-configured-roles-{Guid.NewGuid():n}.db");

    [Fact]
    public async Task A_role_follows_the_settings_and_a_loss_of_permissions_ends_the_sessions_of_its_users()
    {
        var both = Role(0, "Investigator", "identity/users:read", "identity/links:read");
        string direct = "", member = "", other = "";
        var directToken = await RefreshTokenAsync("direct");
        var memberToken = await RefreshTokenAsync("member");
        var otherToken = await RefreshTokenAsync("other");
        await StartedAsync(both, async services =>
        {
            direct = await UserAsync(services, "direct", [RoleId]);
            member = await UserAsync(services, "member", []);
            other = await UserAsync(services, "other", []);
            // A name that today's rules for user names refuse.
            var users = services.GetRequiredService<IUserStore>();
            await users.SaveAsync((await users.FindAsync(Tenant, "member"))! with { UserName = "Jane Doe" });
            await services.GetRequiredService<ITenantMembershipStore>().SaveAsync(new(Tenant, "member", TenantMembershipStatus.Active, new HashSet<string> { RoleId }, new HashSet<string>()));
            Assert.True(await GrantedAsync(services, "direct", "identity/links:read"));
            Assert.True(await GrantedAsync(services, "member", "identity/links:read"));
        });

        await StartedAsync(both, async services => Assert.Equal(direct, await StampAsync(services, "direct")));

        await StartedAsync(Role(0, "Investigator", "identity/users:read"), async services =>
        {
            Assert.True(await GrantedAsync(services, "direct", "identity/users:read"));
            Assert.False(await GrantedAsync(services, "direct", "identity/links:read"));
            Assert.NotEqual(direct, await StampAsync(services, "direct"));
            Assert.NotEqual(member, await StampAsync(services, "member"));
            Assert.Equal(other, await StampAsync(services, "other"));
            Assert.False(await RefreshesAsync(directToken));
            Assert.False(await RefreshesAsync(memberToken));
            Assert.True(await RefreshesAsync(otherToken));
            direct = await StampAsync(services, "direct");
        });

        await StartedAsync([], async services =>
        {
            Assert.False(await GrantedAsync(services, "direct", "identity/users:read"));
            Assert.NotEqual(direct, await StampAsync(services, "direct"));
        });

        await StartedAsync(both, async services => Assert.True(await GrantedAsync(services, "direct", "identity/links:read")));
    }

    [Fact]
    public async Task Nodes_that_start_together_agree_on_the_role()
    {
        await StartedAsync(Role(0, "Investigator", "identity/users:read", "identity/links:read"), services => UserAsync(services, "direct", [RoleId]));

        var tokens = new List<string>();
        for (var i = 0; i < 20; i++) tokens.Add(await RefreshTokenAsync("direct"));

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => StartedAsync(Role(0, "Investigator", "identity/users:read"), async services =>
        {
            Assert.True(await GrantedAsync(services, "direct", "identity/users:read"));
            Assert.False(await GrantedAsync(services, "direct", "identity/links:read"));
        })));

        foreach (var token in tokens) Assert.False(await RefreshesAsync(token));
    }

    [Fact]
    public async Task A_start_that_fails_before_the_sessions_end_is_finished_by_the_next()
    {
        var token = await RefreshTokenAsync("direct");
        var stamp = "";
        await StartedAsync(Role(0, "Investigator", "identity/users:read"), async services => stamp = await UserAsync(services, "direct", [RoleId]));

        _tokensAvailable = false;
        Assert.Contains("the end of a user's tokens", await RefusalAsync([]));
        _tokensAvailable = true;

        await StartedAsync([], async services =>
        {
            Assert.NotEqual(stamp, await StampAsync(services, "direct"));
            Assert.False(await RefreshesAsync(token));
            stamp = await StampAsync(services, "direct");
        });
        await StartedAsync([], async services => Assert.Equal(stamp, await StampAsync(services, "direct")));
    }

    [Fact]
    public async Task The_administrator_never_takes_over_a_role_that_was_in_the_settings()
    {
        await StartedAsync(Role(0, "Investigator", "identity/users:read"), services => UserAsync(services, "direct", [RoleId]));

        var refusal = await RefusalAsync(new() { ["SeedAdminUserName"] = "admin", ["SeedAdminPassword"] = TestAdmin.Password, ["SeedAdminRoleName"] = "investigator" });

        Assert.Contains("The administrator role can't be 'investigator'", refusal);
        await StartedAsync([], async services => Assert.False(await GrantedAsync(services, "direct", "identity/users:read")));
    }

    [Theory]
    [InlineData("Roles:0:Id", "configured-x", "Id")]
    [InlineData("Roles:0:Name", "reader", "has no Permissions")]
    [InlineData("Roles:0:Permissions:0", "identity/users:read", "Its Name must have")]
    [InlineData("Roles:0:Permission:0", "identity/users:read", "Permission")]
    public async Task A_role_that_is_incomplete_or_misspelled_stops_the_start(string setting, string value, string reason) =>
        Assert.Contains(reason, await RefusalAsync(new() { [setting] = value }));

    [Fact]
    public async Task A_name_that_is_taken_stops_the_start()
    {
        Assert.Contains("the administrator role", await RefusalAsync(Role(0, "Administrator", "identity/users:read")));
        await StartedAsync(new() { ["SeedAdminUserName"] = "admin", ["SeedAdminPassword"] = TestAdmin.Password, ["SeedAdminRoleName"] = "boss" }, _ => Task.CompletedTask);
        Assert.Contains("another role in the database", await RefusalAsync(Role(0, "Boss", "identity/users:read")));
        Assert.Contains("more than once", await RefusalAsync(new(Role(0, "reader", "identity/users:read").Concat(Role(1, "Reader", "identity/links:read")))));
    }

    public async ValueTask DisposeAsync()
    {
        await _tokens.DisposeAsync();
        File.Delete(_database);
    }

    private sealed class EveryoneIsActive : IUserTokenEligibility
    {
        public ValueTask<bool> IsEligibleAsync(string tenantId, string userId, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    }

    private async Task<string> RefreshTokenAsync(string user) =>
        (await _tokens.TokenService.IssueAsync(new(user, Tenant, ["identity/links:read"]) { CanonicalUserId = user })).RefreshToken!;

    private async Task<bool> RefreshesAsync(string token)
    {
        await using var scope = _tokens.Services.CreateAsyncScope();
        try
        {
            await scope.ServiceProvider.GetRequiredService<ITokenService>().RefreshAsync(new(token));
            return true;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static Dictionary<string, string?> Role(int index, string name, params string[] permissions)
    {
        var settings = new Dictionary<string, string?> { [$"Roles:{index}:Name"] = name };
        for (var i = 0; i < permissions.Length; i++) settings[$"Roles:{index}:Permissions:{i}"] = permissions[i];
        return settings;
    }

    private async Task StartedAsync(Dictionary<string, string?> settings, Func<IServiceProvider, Task> act)
    {
        await using var host = await ShellActivationHost.StartFromConfigurationAsync<AspNetCoreIdentityEntityFrameworkCoreFeature>(
            Environments.Production, "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore",
            new Dictionary<string, string?>(settings) { ["Provider"] = "Sqlite", ["ConnectionString"] = $"Data Source={_database};Pooling=False" },
            services => services.AddScoped(_ => _tokensAvailable
                ? _tokens.Services.CreateScope().ServiceProvider.GetRequiredService<ITokenService>()
                : throw new InvalidOperationException("The token store is down.")));
        var shell = await host.ActivateShellAsync();
        await using var scope = shell.ServiceProvider.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<IPersistenceAccessContextBinder>().Bind(PersistenceAccessContext.Scoped(new PersistenceScope(Tenant)));
        await act(scope.ServiceProvider);
    }

    private async Task<string> RefusalAsync(Dictionary<string, string?> settings) =>
        (await Assert.ThrowsAnyAsync<Exception>(() => StartedAsync(settings, _ => Task.CompletedTask))).ToString();

    private static async Task<string> UserAsync(IServiceProvider services, string id, HashSet<string> roles)
    {
        var users = services.GetRequiredService<UserManager<AspNetCoreIdentityUser>>();
        Assert.True((await users.CreateAsync(new() { Id = id, UserName = id, TenantId = Tenant })).Succeeded);
        var store = services.GetRequiredService<IUserStore>();
        await store.SaveAsync((await store.FindAsync(Tenant, id))! with { RoleIds = roles });
        return await StampAsync(services, id);
    }

    private static async Task<string> StampAsync(IServiceProvider services, string id) =>
        (await services.GetRequiredService<UserManager<AspNetCoreIdentityUser>>().FindByIdAsync(id))!.SecurityStamp!;

    private static async Task<bool> GrantedAsync(IServiceProvider services, string user, string permission) =>
        (await services.GetRequiredService<ICurrentSubjectPermissionAuthorizer>().AuthorizeAsync(new(Tenant, user, permission))).Status == CurrentSubjectPermissionStatus.Granted;
}
