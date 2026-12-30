using Azure.Core;
using Azure.Identity;
using Elsa.Connections.AzureIdentity;
using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Resolution;
using Elsa.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class AzureNamedCredentialTests
{
    private const string Tenant = "tenant-a";

    [Fact]
    public async Task A_connection_uses_a_token_for_the_scope_of_its_named_credential()
    {
        var token = await ResolveAsync(new Identity(scope => $"token-for-{scope}"), scope: "api://orders/.default");

        Assert.Equal("token-for-api://orders/.default", token);
    }

    [Fact]
    public async Task A_refused_sign_in_is_logged_with_the_name_of_the_credential()
    {
        var log = new RecordingLogger();

        var refusal = await Assert.ThrowsAsync<AuthenticationFailedException>(() =>
            ResolveAsync(new Identity(_ => throw new AuthenticationFailedException("made-up refusal")), scope: "api://orders/.default", log));

        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("orders-api") && entry.Exception == refusal);
    }

    [Fact]
    public async Task A_credential_without_a_scope_is_refused_by_name()
    {
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => ResolveAsync(new Identity(_ => "unused"), scope: null));

        Assert.Contains("orders-api", refusal.Message, StringComparison.Ordinal);
    }

    private static async Task<string> ResolveAsync(TokenCredential identity, string? scope, ILogger? log = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Elsa:Credentials:orders-api:Kind"] = "azure",
            ["Elsa:Credentials:orders-api:AllowedHosts:0"] = "orders.example",
            ["Elsa:Credentials:orders-api:Scope"] = scope
        }).Build();
        await using var provider = ConnectionsTestComposition.CreateProvider(configuration, configure: services =>
        {
            // The composition registers its configuration only with the modules it adds.
            services.AddSingleton<IConfiguration>(configuration);
            services.AddAzureNamedCredentials(identity);
            if (log is not null)
                services.AddLogging(logging => logging.AddProvider(new ConnectionsLoggerProvider(log)));
        });
        await using var scopeOfRequest = provider.CreateAsyncScope();
        await scopeOfRequest.ServiceProvider.GetRequiredService<IConnectionManager>().CreateAsync(Tenant, new()
        {
            Name = "orders",
            AuthScheme = HttpAuthSchemes.Bearer,
            Settings = new Dictionary<string, string> { [HttpConnectionSettingKeys.AllowedHosts] = "orders.example" },
            SecretFields = new Dictionary<string, ConnectionSecretFieldInput>
            {
                [HttpConnectionSecretFields.Token] = new() { SourceKind = ConnectionCredentialSourceKinds.NamedCredential, NamedCredentialName = "orders-api" }
            }
        });
        await using var connection = await scopeOfRequest.ServiceProvider.GetRequiredService<IConnectionResolver>()
            .ResolveAsync(new() { TenantId = Tenant, Name = "orders" });
        return (await connection.GetSensitiveAsync(HttpConnectionSecretFields.Token)).Reveal();
    }

    private sealed class Identity(Func<string, string> issue) : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext request, CancellationToken cancellationToken) =>
            new(issue(Assert.Single(request.Scopes)), DateTimeOffset.MaxValue);

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext request, CancellationToken cancellationToken) =>
            new(GetToken(request, cancellationToken));
    }
}
