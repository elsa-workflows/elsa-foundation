using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Foundation.Identity.ExternalAuthentication.Oidc.TokenFile;

/// <summary>Reads the file for every sign-in, because the platform replaces the token before it expires.</summary>
internal sealed class TokenFileAssertionSource(IOptions<OidcTokenFileOptions> options, ILogger<TokenFileAssertionSource> logger) : IOidcClientAssertionSource
{
    public async ValueTask<string?> GetAsync(string authority, string clientId, CancellationToken cancellationToken = default)
    {
        if (!options.Value.Authorities.Contains(authority, StringComparer.Ordinal))
        {
            logger.LogWarning("The connection to '{Authority}' asks for the token of this host, but Authorities of FoundationIdentityExternalOidcTokenFile doesn't name it.", authority);
            return null;
        }
        try
        {
            var token = (await File.ReadAllTextAsync(options.Value.TokenFile!, cancellationToken)).Trim();
            if (token.Length > 0) return token;
            logger.LogWarning("The token file of this host is empty, so sign-in through '{Authority}' isn't possible.", authority);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Every visit to the sign-in page checks the connection, so this leaves out the stack trace.
            logger.LogWarning("The token of this host could not be read, so sign-in through '{Authority}' isn't possible: {Reason}", authority, exception.Message);
        }
        return null;
    }
}
