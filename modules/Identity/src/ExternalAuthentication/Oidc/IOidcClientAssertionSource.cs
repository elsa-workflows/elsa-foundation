using Elsa.Foundation.Identity.Core.Authorization;

namespace Elsa.Foundation.Identity.ExternalAuthentication.Oidc;

/// <summary>
/// Supplies the signed token with which this host proves itself to an identity provider in place of a client secret, for
/// connections with <c>clientAuthentication</c> <c>private_key_jwt</c>. There is no default. Return a token only for an
/// authority the host trusts: whoever manages connections chooses the authority, and that server receives the token.
/// It runs in the tenant of the host. An exception is logged and makes the connection not ready.
/// </summary>
[ReplacementContract]
public interface IOidcClientAssertionSource
{
    /// <returns>The token, or null when there is none for this authority and client.</returns>
    ValueTask<string?> GetAsync(string authority, string clientId, CancellationToken cancellationToken = default);
}
