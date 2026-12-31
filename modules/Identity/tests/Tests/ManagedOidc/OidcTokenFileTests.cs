using System.Security.Cryptography;
using CShells.Lifecycle;
using Elsa.Foundation.Identity.ExternalAuthentication.Core;
using Elsa.Foundation.Identity.ExternalAuthentication.Oidc;
using Elsa.Foundation.Identity.ExternalAuthentication.Oidc.TokenFile;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Types;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Elsa.Foundation.Identity.Tests.ManagedOidc;

public sealed class OidcTokenFileTests : IDisposable
{
    private const string FeatureName = "FoundationIdentityExternalOidcTokenFile";
    private readonly string tokenFile = Path.GetTempFileName();

    [Fact]
    public async Task Sign_in_uses_the_token_that_the_platform_wrote_last_and_sends_no_secret()
    {
        await using var server = await ControlledOidcServer.Start();
        server.Authentication = "private_key_jwt";
        await using var provider = Services(services => services.AddFoundationExternalOidcTokenFile(options =>
        {
            options.Authorities = [server.Issuer];
            options.TokenFile = tokenFile;
        }));
        var protocol = provider.GetRequiredService<IExternalAuthenticationProtocol>();
        await File.WriteAllTextAsync(tokenFile, "first-token");
        var (nonce, verifier) = (Random(), Random());
        var challenge = await protocol.ChallengeAsync(Connection(server), new(ControlledOidcServer.Callback, Random(), nonce, verifier));
        Assert.Equal(ExternalProtocolFailure.None, challenge.Failure);
        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        using var response = await browser.GetAsync(challenge.AuthorizationUrl);
        var returned = QueryHelpers.ParseQuery(response.Headers.Location!.Query);

        await File.WriteAllTextAsync(tokenFile, "second-token\n");
        server.ClientAssertion = "second-token";
        var result = await protocol.RedeemAsync(Connection(server), new(ControlledOidcServer.Callback, returned["code"]!, nonce, verifier,
            challenge.Issuer!, challenge.CredentialBinding!, returned["iss"]));

        Assert.Equal(ExternalProtocolFailure.None, result.Failure);
        Assert.Equal("opaque-Subject", result.Identity!.Subject);
    }

    [Fact]
    public async Task A_connection_is_not_ready_without_a_token_for_its_authority()
    {
        await using var server = await ControlledOidcServer.Start();
        await File.WriteAllTextAsync(tokenFile, "token");

        Assert.Equal(ExternalProtocolFailure.SecretUnavailable, await Check(null));
        Assert.Equal(ExternalProtocolFailure.SecretUnavailable, await Check(options => options.Authorities = ["https://other.example"]));
        Assert.Equal(ExternalProtocolFailure.SecretUnavailable, await Check(options => options.TokenFile = tokenFile + ".missing"));
        Assert.Equal(ExternalProtocolFailure.None, await Check(_ => { }));
        await File.WriteAllTextAsync(tokenFile, "\n");
        Assert.Equal(ExternalProtocolFailure.SecretUnavailable, await Check(_ => { }));

        async Task<ExternalProtocolFailure> Check(Action<OidcTokenFileOptions>? configure)
        {
            await using var provider = Services(services =>
            {
                if (configure is not null) services.AddFoundationExternalOidcTokenFile(options =>
                {
                    options.Authorities = [server.Issuer];
                    options.TokenFile = tokenFile;
                    configure(options);
                });
            });
            return (await provider.GetRequiredService<IExternalAuthenticationProtocol>().CheckAsync(Connection(server))).Failure;
        }
    }

    [Fact]
    public async Task A_host_can_supply_the_token_in_its_own_way()
    {
        await using var server = await ControlledOidcServer.Start();
        await using var provider = Services(services =>
        {
            services.AddSingleton<IOidcClientAssertionSource, OwnSource>();
            services.AddFoundationExternalOidcTokenFile(options => (options.Authorities, options.TokenFile) = (["https://other.example"], tokenFile));
        });
        Assert.Equal(ExternalProtocolFailure.None, (await provider.GetRequiredService<IExternalAuthenticationProtocol>().CheckAsync(Connection(server))).Failure);
    }

    [Fact]
    public async Task A_source_that_fails_makes_only_its_connection_unready()
    {
        await using var server = await ControlledOidcServer.Start();
        await using var provider = Services(services => services.AddSingleton<IOidcClientAssertionSource>(_ => throw new InvalidOperationException("no certificate")));
        Assert.Equal(ExternalProtocolFailure.SecretUnavailable, (await provider.GetRequiredService<IExternalAuthenticationProtocol>().CheckAsync(Connection(server))).Failure);
    }

    [Fact]
    public async Task A_client_secret_next_to_the_token_is_refused()
    {
        await using var server = await ControlledOidcServer.Start();
        await using var provider = Services(services => services.AddSingleton<IOidcClientAssertionSource, OwnSource>());
        var connection = Connection(server) with { Secrets = new Dictionary<string, SecretReference> { ["clientSecret"] = new("unused", SecretTypeNames.Text) } };
        Assert.Equal(ExternalProtocolFailure.InvalidConfiguration, (await provider.GetRequiredService<IExternalAuthenticationProtocol>().CheckAsync(connection)).Failure);
    }

    [Fact]
    public async Task The_shell_starts_only_with_a_token_file_and_the_authorities_that_may_receive_it()
    {
        await using (var complete = await Start(new() { ["Authorities:0"] = "https://identity.example", ["TokenFile"] = tokenFile }))
            await complete.ActivateShellAsync();
        await using (var withoutAuthorities = await Start(new() { ["TokenFile"] = tokenFile }))
            Assert.Contains("needs the Authorities", (await Assert.ThrowsAnyAsync<Exception>(withoutAuthorities.ActivateShellAsync)).ToString(), StringComparison.Ordinal);
        await using (var withoutFile = await Start(new() { ["Authorities:0"] = "https://identity.example", ["TokenFile"] = " " }))
            Assert.Contains("needs a TokenFile", (await Assert.ThrowsAnyAsync<Exception>(withoutFile.ActivateShellAsync)).ToString(), StringComparison.Ordinal);

        static Task<Microsoft.AspNetCore.Builder.WebApplication> Start(Dictionary<string, string?> settings) =>
            ShellActivationHost.StartFromConfigurationAsync<OidcTokenFileFeature>(Environments.Production, FeatureName, settings,
                requiredFeatures: typeof(ManagedOidcFeature));
    }

    public void Dispose() => File.Delete(tokenFile);

    private static ConnectionRecord Connection(ControlledOidcServer server) => new()
    {
        Id = "owned-provider", Key = "company", Settings = new Dictionary<string, string>
            { ["authority"] = server.Issuer, ["clientId"] = ControlledOidcServer.ClientId, ["clientAuthentication"] = "private_key_jwt" }
    };

    private static ServiceProvider Services(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostEnvironment>(new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = Environments.Development });
        services.AddFoundationExternalOidc(options => options.AllowLoopbackHttpForDevelopment = true);
        configure(services);
        return services.BuildServiceProvider();
    }

    private static string Random() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    private sealed class OwnSource : IOidcClientAssertionSource
    {
        public ValueTask<string?> GetAsync(string authority, string clientId, CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>("own-token");
    }
}
