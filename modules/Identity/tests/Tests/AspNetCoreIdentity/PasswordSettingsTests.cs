using CShells.Lifecycle;
using Elsa.Foundation.Identity.AspNetCoreIdentity;
using Elsa.Foundation.Identity.AspNetCoreIdentity.EntityFrameworkCore;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Extensions;
using Elsa.Foundation.Identity.AspNetCoreIdentity.PasswordSignIn;
using Elsa.Foundation.Identity.Core.Authentication;
using Elsa.Foundation.Identity.Core.Iam;
using Elsa.Foundation.Identity.Core.Ownership;
using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.Tests.AspNetCoreIdentity;

/// <summary>The password settings of a host, through real shell starts.</summary>
public sealed class PasswordSettingsTests : IDisposable
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"elsa-password-settings-{Guid.NewGuid():n}.db");

    [Theory]
    [InlineData(null, null, true, 6)]
    [InlineData("false", "14", false, 14)]
    public async Task The_settings_reach_the_options(string? passwordSignIn, string? length, bool enabled, int expectedLength)
    {
        var options = await OptionsAsync(passwordSignIn, length);

        Assert.Equal((enabled, expectedLength), (options.Enabled, options.MinimumPasswordLength));
    }

    [Theory]
    [InlineData("off", null)]
    [InlineData("", null)]
    [InlineData(null, "fourteen")]
    [InlineData(null, "5")]
    public async Task A_value_the_host_can_not_use_stops_the_start(string? passwordSignIn, string? length) =>
        await Assert.ThrowsAnyAsync<Exception>(() => OptionsAsync(passwordSignIn, length));

    [Fact]
    public async Task Without_the_setting_passwords_stay_off_when_the_host_turned_them_off_in_code()
    {
        var options = await OptionsAsync(null, null, services => services.Configure<AspNetCoreIdentityOptions>(configured => configured.Enabled = false));

        Assert.False(options.Enabled);
    }

    [Fact]
    public async Task The_host_warns_only_when_nobody_can_sign_in()
    {
        Assert.Contains("nobody can sign in", Assert.Single(await WarningsAsync()));
        Assert.Contains("could not be checked", Assert.Single(await WarningsAsync(services => services.AddScoped<IAuthenticationProviderSource, Unavailable>())));

        // On the first start the connection becomes ready when the role from the settings has been created.
        Assert.Empty(await WarningsAsync(services => services.AddScoped<IAuthenticationProviderSource, ReadyOnceItsRoleExists>()));
    }

    [Fact]
    public async Task A_longer_minimum_does_not_stop_a_host_whose_administrator_has_a_shorter_password()
    {
        var length = 6;
        Task<WebApplication> Start() => StartWithDatabaseAsync(services => services.Configure<AspNetCoreIdentityOptions>(options => options.MinimumPasswordLength = length),
            new() { ["SeedAdminUserName"] = "admin", ["SeedAdminPassword"] = "Shorter1!" });
        await using (var first = await Start()) await first.ActivateShellAsync();

        length = 14;

        await using (var second = await Start()) await second.ActivateShellAsync();
        File.Delete(_database);
        await using var empty = await Start();
        Assert.Contains("PasswordTooShort", (await Assert.ThrowsAnyAsync<Exception>(() => empty.ActivateShellAsync())).ToString());
    }

    public void Dispose() => File.Delete(_database);

    private static async Task<AspNetCoreIdentityOptions> OptionsAsync(string? passwordSignIn, string? length, Action<IServiceCollection>? configure = null)
    {
        // CShells enables a feature by its section, so the section needs one setting.
        var settings = new Dictionary<string, string?> { ["IsDefault"] = "false" };
        if (passwordSignIn is not null) settings["PasswordSignIn"] = passwordSignIn;
        if (length is not null) settings["MinimumPasswordLength"] = length;
        await using var host = await ShellActivationHost.StartFromConfigurationAsync<AspNetCoreIdentityFeature>(
            Environments.Production, "FoundationIdentityAspNetCoreIdentity", settings, configure);
        return (await host.ActivateShellAsync()).ServiceProvider.GetRequiredService<IOptions<AspNetCoreIdentityOptions>>().Value;
    }

    private async Task<IReadOnlyList<string>> WarningsAsync(Action<IServiceCollection>? configure = null)
    {
        File.Delete(_database);
        var logs = new Warnings();
        await using var host = await StartWithDatabaseAsync(services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            services.Configure<AspNetCoreIdentityOptions>(options => options.Enabled = false);
            configure?.Invoke(services);
        }, new() { ["Roles:0:Name"] = "Reader", ["Roles:0:Permissions:0"] = "identity/users:read" });
        await host.ActivateShellAsync();
        return logs.Messages;
    }

    private Task<WebApplication> StartWithDatabaseAsync(Action<IServiceCollection> configure, Dictionary<string, string?> settings) =>
        ShellActivationHost.StartFromConfigurationAsync<AspNetCoreIdentityEntityFrameworkCoreFeature>(
            Environments.Production, "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore",
            new Dictionary<string, string?>(settings) { ["Provider"] = "Sqlite", ["ConnectionString"] = $"Data Source={_database};Pooling=False" }, configure);

    private sealed class ReadyOnceItsRoleExists(IRoleStore roles, IPersistenceAccessContextBinder access) : IAuthenticationProviderSource
    {
        public async ValueTask<IReadOnlyList<AuthenticationProviderDescriptor>> ListAsync(CancellationToken cancellationToken = default)
        {
            access.Bind(PersistenceAccessContext.Scoped(new PersistenceScope("default")));
            return await roles.FindAsync("default", "configured-reader", cancellationToken) is null ? [] :
                [new("external:company", "Company", "oidc", ProviderCapabilities.ExternalOidcDefault, null, true, false, new("/sign-in", "POST", "scheme"))];
        }
    }

    private sealed class Unavailable : IAuthenticationProviderSource
    {
        public ValueTask<IReadOnlyList<AuthenticationProviderDescriptor>> ListAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The connections can't be read.");
    }

    private sealed class Warnings : ILoggerProvider, ILogger
    {
        public List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => categoryName == typeof(PasswordSignInOffReporter).FullName ? this : NullLogger.Instance;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
        public void Dispose() { }
    }
}
