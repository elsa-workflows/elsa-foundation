using CShells.Features;
using CShells.Lifecycle;
using Elsa.Foundation.Identity.Extensions;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.ExternalAuthentication.Oidc.TokenFile;

public static class OidcTokenFileRegistration
{
    public static IServiceCollection AddFoundationExternalOidcTokenFile(this IServiceCollection services, Action<OidcTokenFileOptions> configure)
    {
        services.AddOptions<OidcTokenFileOptions>().Configure(configure)
            .Validate(options => options.Authorities.Count > 0 && options.Authorities.All(authority => !string.IsNullOrWhiteSpace(authority)),
                "FoundationIdentityExternalOidcTokenFile needs the Authorities that may receive the token of this host.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.TokenFile),
                "FoundationIdentityExternalOidcTokenFile needs a TokenFile, in its setting or in AZURE_FEDERATED_TOKEN_FILE.");
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, OidcTokenFileActivation>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IShellInitializer, OidcTokenFileActivation>());
        services.EnsureReplacementContract<IOidcClientAssertionSource, TokenFileAssertionSource>();
        return services;
    }
}

/// <summary>Validates the options at start. <c>ValidateOnStart</c> would do that only outside a shell.</summary>
internal sealed class OidcTokenFileActivation(IOptions<OidcTokenFileOptions> options) : IHostedService, IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken)
    {
        _ = options.Value;
        return Task.CompletedTask;
    }
    public Task StartAsync(CancellationToken cancellationToken) => InitializeAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestExtension("capabilityGroupId", "elsa.external-authentication")]
[ManifestFeatureCategory("Identity")]
[ShellFeature(name: "FoundationIdentityExternalOidcTokenFile", DisplayName = "OpenID Connect without a client secret",
    Description = "Proves this host to the identity provider with a token from a file that the platform keeps up to date, such as the workload identity of AKS.",
    DependsOn = ["FoundationIdentityExternalOidc"])]
public class OidcTokenFileFeature : IShellFeature
{
    [ManifestSetting(DisplayName = "Authorities", Description = "The only authorities that may receive the token, exactly as in the settings of the connection.", Category = "Security")]
    public List<string> Authorities { get; set; } = [];

    [ManifestSetting(DisplayName = "Token file", Description = "Path of the file with the token. The default is the path in AZURE_FEDERATED_TOKEN_FILE, which AKS sets.", Category = "Security")]
    public string? TokenFile { get; set; }

    public virtual void ConfigureServices(IServiceCollection services) => services.AddFoundationExternalOidcTokenFile(options =>
    {
        options.Authorities = Authorities;
        if (TokenFile is not null) options.TokenFile = TokenFile;
    });
}
