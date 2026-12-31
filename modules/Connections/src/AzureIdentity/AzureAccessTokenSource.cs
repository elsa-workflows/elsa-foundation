using Azure.Core;
using Elsa.Connections.Core.NamedCredentials;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using AccessToken = Elsa.Connections.Core.NamedCredentials.AccessToken;

namespace Elsa.Connections.AzureIdentity;

/// <summary>
/// Gives a named credential of kind <c>azure</c> an access token for its <c>Scope</c> setting. It asks for one on every
/// request and leaves keeping and renewing tokens to the <see cref="TokenCredential"/>.
/// </summary>
internal sealed partial class AzureAccessTokenSource(
    TokenCredential credential,
    IConfiguration? configuration,
    ILogger<AzureAccessTokenSource> logger) : IAccessTokenSource
{
    public string Kind => "azure";

    public async ValueTask<AccessToken> GetTokenAsync(AccessTokenRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var scope = configuration?[$"{NamedCredentialOptionKeys.SectionName}:{request.Name}:Scope"];
            if (string.IsNullOrWhiteSpace(scope))
                throw new InvalidOperationException($"Named credential '{request.Name}' has no Scope setting.");

            var token = await credential.GetTokenAsync(new TokenRequestContext([scope]), cancellationToken);
            return new(token.TokenType, token.Token, token.ExpiresOn);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // A workflow run reports only that its connection is unavailable, so the reason is logged here.
            LogNoToken(logger, request.Name, exception);
            throw;
        }
    }

    [LoggerMessage(LogLevel.Error, "No Azure access token for the named credential {CredentialName}.")]
    private static partial void LogNoToken(ILogger logger, string credentialName, Exception exception);
}
