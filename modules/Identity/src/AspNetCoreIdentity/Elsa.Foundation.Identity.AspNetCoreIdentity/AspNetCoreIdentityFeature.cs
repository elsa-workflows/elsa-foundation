using CShells;
using CShells.AspNetCore.Features;
using CShells.Features;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.AspNetCoreIdentity.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Elsa.Foundation.Identity.AspNetCoreIdentity;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Identity")]
[ManifestFeatureCategory("Security")]
[ShellFeature(
    name: "FoundationIdentityAspNetCoreIdentity",
    DisplayName = "Foundation Identity ASP.NET Core Identity",
    Description = "Registers the ASP.NET Core Identity-backed IAM substrate, cookie sign-in surface, and principal factory."
)]
public class AspNetCoreIdentityFeature : IWebShellFeature
{
    [ManifestSetting(DisplayName = "Is default provider", Description = "Advertises this password/login-page provider as the default in bootstrap, so Studio challenges it (redirecting to the login page) when a session is required.", Category = "Identity", DefaultValue = "false")]
    public bool IsDefault { get; set; }

    [ManifestSetting(DisplayName = "Allowed return URL origins", Description = "Absolute origins (e.g. https://localhost:7030) a post-login returnUrl may redirect back to, in addition to same-origin paths. Set to the Studio origin when Studio is hosted separately from the backend.", Category = "Identity")]
    public string[]? AllowedReturnUrlOrigins { get; set; }

    [ManifestSetting(DisplayName = "Session lifetime", Description = "Absolute durable session lifetime, between one minute and thirty days. Refresh never extends it.", Category = "Identity", DefaultValue = "08:00:00")]
    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromHours(8);

    [ManifestSetting(DisplayName = "Password sign-in", Description = "Whether people can sign in with a user name and password. Set it to false when everyone signs in through an external provider.", Category = "Identity", DefaultValue = "true")]
    public bool? PasswordSignIn { get; set; }

    [ManifestSetting(DisplayName = "Minimum password length", Description = "The length a new password must have at least, from 6 to 128. Existing passwords keep working.", Category = "Identity", DefaultValue = "6")]
    public int? MinimumPasswordLength { get; set; }

    public void ConfigureServices(IServiceCollection services)
    {
        RefuseUnreadableSettings(services);
        services.AddElsaEndpoints();
        services.AddFoundationAspNetCoreIdentity(options =>
        {
            options.IsDefault = IsDefault;
            // Without the setting, what the host chose in code stays.
            options.Enabled = PasswordSignIn ?? options.Enabled;
            options.MinimumPasswordLength = MinimumPasswordLength ?? options.MinimumPasswordLength;
            options.SessionLifetime = SessionLifetime;
            if (AllowedReturnUrlOrigins is { Length: > 0 })
                options.AllowedReturnUrlOrigins = AllowedReturnUrlOrigins;
        });
    }

    /// <summary>The binder of the shell skips a value it can't read. Then <c>"PasswordSignIn": "off"</c> would leave passwords on.</summary>
    private void RefuseUnreadableSettings(IServiceCollection services)
    {
        if (services.LastOrDefault(service => service.ServiceType == typeof(ShellSettings))?.ImplementationInstance is not ShellSettings shell) return;
        Refuse(nameof(PasswordSignIn), PasswordSignIn is null, "true or false");
        Refuse(nameof(MinimumPasswordLength), MinimumPasswordLength is null, "a whole number");

        void Refuse(string setting, bool unread, string expected)
        {
            var key = $"FoundationIdentityAspNetCoreIdentity:{setting}";
            if (unread && shell.ConfigurationData.Any(entry => entry.Value is not null && entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"{key} must be {expected}.");
        }
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment) =>
        AspNetCoreIdentityApi.MapAspNetCoreIdentityApi(endpoints);
}
